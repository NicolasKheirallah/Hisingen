"""Follows spare solar power with the charger's current limit.

Pure Python, like ``engine``. ``step`` looks at one reading and says what to send, if anything;
``applied`` records it once the charger's integration has accepted it, so a failed call is tried
again instead of being believed.
"""
from __future__ import annotations

from dataclasses import asdict, dataclass, fields, replace
from datetime import datetime, timedelta
from typing import Any

from .const import STATUS_ERROR, STATUS_FINISHED, STATUS_UNPLUGGED

LIMITER_EASEE = "easee"
LIMITER_NUMBER = "number"

STATUS_OFF = "off"
STATUS_PLAN = "plan_running"
STATUS_NO_CAR = "waiting_for_car"
STATUS_NO_SURPLUS = "waiting_for_sun"
STATUS_STARTING = "starting"
STATUS_CHARGING = "charging"
STATUS_HOLDING = "holding_minimum"
STATUS_CAR_DONE = "car_finished"
STATUS_UNAVAILABLE = "charger_unavailable"
STATUS_NO_READING = "no_grid_reading"

# A car draws nothing below 6 A (IEC 61851), so a lower limit is a pause by another name.
MINIMUM_CURRENT = 6
BETWEEN_COMMANDS = timedelta(seconds=60)
FRESH_FOR = timedelta(minutes=5)

CHARGING_STATES = frozenset({"charging", "lb_waiting", "ev_waiting", "ready_to_charge", "awaiting_load_balancing"})
# The Easee integration's words for states the engine knows under NexBlue's names.
EASEE_STATES = {"disconnected": STATUS_UNPLUGGED, "completed": STATUS_FINISHED}


@dataclass
class SolarSetup:
    limiter: str
    limiter_target: str  # the Easee charger id, or the number entity
    grid_power: str
    grid_export: str | None = None
    phases: int = 3
    voltage: float = 230.0
    minimum_current: int = MINIMUM_CURRENT
    maximum_current: int = 16
    reserve_w: float = 100.0
    start_after_s: int = 120
    stop_after_s: int = 300

    def problem(self) -> str | None:
        if self.limiter not in (LIMITER_EASEE, LIMITER_NUMBER):
            return "The limiter type must be easee or number."
        if not self.limiter_target:
            return "The limiter needs an Easee charger id or a number entity."
        if self.phases not in (1, 3):
            return "The car charges on 1 or 3 phases."
        if not 100 <= self.voltage <= 260:
            return "The voltage is the one between a phase and neutral, 230 in most of Europe."
        if not MINIMUM_CURRENT <= self.minimum_current <= self.maximum_current <= 40:
            return "The current must be between 6 and 40 A, with the minimum at or below the maximum."
        if self.reserve_w < 0 or self.start_after_s < 0 or self.stop_after_s < 0:
            return "The reserve and the delays cannot be negative."
        return None

    @property
    def watts_per_amp(self) -> float:
        return self.voltage * self.phases

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> "SolarSetup":
        known = {field.name for field in fields(cls)}
        return cls(**{key: value for key, value in data.items() if key in known})


@dataclass
class SolarState:
    limit_a: int | None = None  # the last limit the charger accepted; 0 is paused, None before the first
    surplus_since: datetime | None = None
    deficit_since: datetime | None = None
    last_sent_at: datetime | None = None
    status: str = STATUS_NO_SURPLUS
    surplus_w: float | None = None
    requested_a: int | None = None  # the last limit sent, whether or not the charger accepted it
    requested_at: datetime | None = None

    def to_dict(self) -> dict[str, Any]:
        """Only what a restart needs. The delays start over, which errs towards waiting."""
        data: dict[str, Any] = {"limit_a": self.limit_a}
        if self.requested_at is not None:
            data["requested_a"] = self.requested_a
            data["requested_at"] = self.requested_at.isoformat()
        return data

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> "SolarState":
        limit = data.get("limit_a")
        requested = data.get("requested_a")
        stamp = data.get("requested_at")
        return cls(
            limit_a=int(limit) if limit is not None else None,
            requested_a=int(requested) if requested is not None else None,
            requested_at=datetime.fromisoformat(stamp) if stamp else None,
        )


@dataclass
class Reading:
    status: str | None
    charger_w: float | None
    grid_import_w: float | None  # below zero while the house exports


@dataclass
class Action:
    limit_a: int | None = None
    switch: str | None = None  # "turn_on" or "turn_off", for a limiter that cannot pause


def step(setup: SolarSetup, state: SolarState, reading: Reading, now: datetime) -> Action | None:
    status = EASEE_STATES.get(reading.status or "", reading.status)
    if status in (None, "unavailable", "unknown", STATUS_ERROR):
        state.status = STATUS_UNAVAILABLE
        state.surplus_since = state.deficit_since = None
        return None
    if status == STATUS_UNPLUGGED:
        state.status = STATUS_NO_CAR
        state.surplus_since = state.deficit_since = None
        if setup.limiter == LIMITER_EASEE:
            # Easee drops its temporary limit when the cable comes out.
            state.limit_a = None
        return None

    drawing = status in CHARGING_STATES
    # A charger held at zero may call itself finished, so that word only counts for a car that was
    # free to charge.
    if status == STATUS_FINISHED and state.limit_a != 0:
        state.status = STATUS_CAR_DONE
        state.surplus_since = state.deficit_since = None
        return None

    surplus: float | None = None
    if reading.grid_import_w is not None:
        charger_w = reading.charger_w if reading.charger_w is not None else (None if drawing else 0.0)
        if charger_w is not None:
            surplus = max(0.0, charger_w) - reading.grid_import_w - setup.reserve_w
    state.surplus_w = surplus
    amps = min(int((surplus or 0.0) // setup.watts_per_amp), setup.maximum_current)
    paused = state.limit_a == 0 or not drawing

    if amps >= setup.minimum_current:
        state.deficit_since = None
        if paused and (state.limit_a in (None, 0) or setup.limiter == LIMITER_NUMBER):
            state.surplus_since = state.surplus_since or now
            state.status = STATUS_STARTING
            if now - state.surplus_since < timedelta(seconds=setup.start_after_s):
                return None
            return _paced(state, now, Action(amps, "turn_on" if setup.limiter == LIMITER_NUMBER else None))
        state.surplus_since = None
        state.status = STATUS_CHARGING
        if not drawing or amps == state.limit_a:
            return None
        return _paced(state, now, Action(amps))

    state.surplus_since = None
    if paused and (state.limit_a in (None, 0) or setup.limiter == LIMITER_NUMBER):
        state.deficit_since = None
        state.status = STATUS_NO_READING if surplus is None else STATUS_NO_SURPLUS
        return None
    state.deficit_since = state.deficit_since or now
    state.status = STATUS_NO_READING if surplus is None else STATUS_HOLDING
    if now - state.deficit_since >= timedelta(seconds=setup.stop_after_s):
        if setup.limiter == LIMITER_NUMBER:
            return _paced(state, now, Action(switch="turn_off"))
        return _paced(state, now, Action(0))
    if state.limit_a != setup.minimum_current:
        return _paced(state, now, Action(setup.minimum_current))
    return None


def _paced(state: SolarState, now: datetime, action: Action) -> Action | None:
    """The meter and the charger report at different moments, so a change needs time to show up in
    both before the next one is worked out."""
    if state.last_sent_at is not None and now - state.last_sent_at < BETWEEN_COMMANDS:
        return None
    return action


def attempted(state: SolarState, now: datetime, action: Action | None = None) -> None:
    state.last_sent_at = now
    if action is not None and action.limit_a is not None:
        state.requested_a = action.limit_a
        state.requested_at = now


def applied(state: SolarState, action: Action) -> None:
    if action.limit_a is not None:
        state.limit_a = action.limit_a
        state.status = STATUS_NO_SURPLUS if action.limit_a == 0 else state.status
        if action.limit_a > 0 and state.surplus_since is not None:
            state.status = STATUS_CHARGING
    if action.switch == "turn_off":
        state.limit_a = 0
        state.status = STATUS_NO_SURPLUS
    state.surplus_since = None
    if action.limit_a == 0 or action.switch == "turn_off":
        state.deficit_since = None


def rehearse(setup: SolarSetup, state: SolarState, now: datetime, plan_active: bool) -> list[dict[str, Any]]:
    """What three overnight failures would leave behind, worked out on a copy of the state.

    Nothing is sent. ``limit_a`` is the limit the charger would be left with, ``None`` when this
    controller has set none, and ``limit_may_remain`` says whether it is below the normal one.
    """
    held = state.limit_a

    def outcome(failure: str, fallback: str, limit: int | None, after_s: int = 0) -> dict[str, Any]:
        return {
            "failure": failure, "fallback": fallback, "after_s": after_s, "limit_a": limit,
            "limit_may_remain": limit is not None and limit < setup.maximum_current,
        }

    if plan_active:
        # A plan owns the charger: the meter is not read, and the plan is stored in Home Assistant.
        return [
            outcome("meter_loss", "plan_unaffected", held),
            outcome("home_assistant_restart", "plan_resumes", held),
            outcome("charger_unavailable", "plan_sends_nothing", held),
        ]

    # Run the real controller against a silent meter until it has nothing left to change.
    trial = replace(state, last_sent_at=None, surplus_since=None, deficit_since=None)
    after = 0
    for seconds in (0, setup.stop_after_s + int(BETWEEN_COMMANDS.total_seconds())):
        moment = now + timedelta(seconds=seconds)
        status = "charging" if trial.limit_a != 0 else "connected"
        action = step(setup, trial, Reading(status, None, None), moment)
        if action is not None:
            attempted(trial, moment, action)
            applied(trial, action)
            after = seconds
    paused = trial.limit_a == 0
    if paused and held != 0:
        after = setup.stop_after_s
    return [
        outcome("meter_loss", "pauses" if paused else "no_change", trial.limit_a, after),
        outcome("home_assistant_restart", "keeps_limit", held),
        outcome("charger_unavailable", "sends_nothing", held),
    ]


def release(setup: SolarSetup, state: SolarState) -> Action | None:
    """Give the charger its normal limit back, if solar charging is what lowered it."""
    if state.limit_a is None or state.limit_a >= setup.maximum_current:
        return None
    return Action(setup.maximum_current)
