"""Home Assistant side of the component: storage, services, listeners and the plan sensor.

Everything that decides anything lives in ``engine``, ``planner`` and ``sessions``. This module
reads entity states into those, carries out the one command the engine may ask for, and publishes
the result where Hisingen reads it.
"""
from __future__ import annotations

import asyncio
import json
import logging
import re
from datetime import datetime, timedelta
from typing import Any
from zoneinfo import ZoneInfo

import voluptuous as vol
from homeassistant.const import EVENT_HOMEASSISTANT_STARTED, EVENT_HOMEASSISTANT_STOP
from homeassistant.core import Event, HomeAssistant, ServiceCall, SupportsResponse, callback
from homeassistant.exceptions import ServiceValidationError
from homeassistant.helpers import config_validation as cv
from homeassistant.helpers.event import async_track_state_change_event, async_track_time_interval
from homeassistant.helpers.storage import Store
from homeassistant.util import dt as dt_util

from . import engine, planner, schedules, solar
from .const import (
    DOMAIN,
    PHASE_CANCELLED,
    PHASE_IDLE,
    STORE_KEY,
    STORE_VERSION,
    TARGET_ADD_KWH,
    TARGET_REACH_PERCENT,
    TERMINAL_PHASES,
)
from .sessions import SessionRecorder, session_average_power_kw

_LOGGER = logging.getLogger(__name__)

VERSION = "1.3.0"
PRICE_SOURCE = "tibber.get_prices"
BANDS_SOURCE = "fixed time bands"
TICK = timedelta(seconds=60)
PRICE_REFRESH = timedelta(minutes=15)
# A service call that never answers must not hold a charger's lock, and with it every evaluation
# and service call for that charger, until Home Assistant restarts.
SERVICE_TIMEOUT = 30

CHARGER_ENTITIES = vol.Schema(
    {
        vol.Optional("switch"): cv.entity_id,
        vol.Optional("charging_state"): cv.entity_id,
        vol.Optional("power"): cv.entity_id,
        vol.Optional("session_energy"): cv.entity_id,
        vol.Optional("charging_enabled"): cv.entity_id,
        vol.Optional("vehicle_battery"): cv.entity_id,
    }
)
CHARGER_ID = vol.Schema({vol.Required("charger_id"): cv.string})
PLAN_SCHEMA = vol.Schema(
    {
        vol.Required("plan_id"): cv.string,
        vol.Required("charger_id"): cv.string,
        vol.Required("charger"): CHARGER_ENTITIES,
        vol.Required("target"): vol.Schema(
            {vol.Required("type"): vol.In([TARGET_ADD_KWH, TARGET_REACH_PERCENT]), vol.Required("value"): vol.Coerce(float)}
        ),
        vol.Required("deadline"): cv.string,
        vol.Optional("time_zone", default="UTC"): cv.string,
        vol.Optional("vehicle", default={}): dict,
        vol.Optional("price", default={}): dict,
        vol.Optional("rate_hint_kw", default=7.4): vol.Coerce(float),
        vol.Optional("windows"): [vol.Schema({vol.Required("start"): cv.string, vol.Required("end"): cv.string})],
        vol.Optional("minimum_percent"): vol.Coerce(int),
    }
)
REGISTER_SCHEMA = vol.Schema(
    {
        vol.Required("charger_id"): cv.string,
        vol.Required("charger"): CHARGER_ENTITIES,
        vol.Optional("tibber_home"): vol.Any(None, cv.string),
    }
)
SOLAR_SCHEMA = vol.Schema(
    {
        vol.Required("charger_id"): cv.string,
        vol.Required("grid_power"): cv.entity_id,
        vol.Optional("grid_export"): cv.entity_id,
        vol.Required("limiter"): vol.Schema(
            {vol.Required("type"): vol.In([solar.LIMITER_EASEE, solar.LIMITER_NUMBER]), vol.Required("target"): cv.string}
        ),
        vol.Optional("phases"): vol.Coerce(int),
        vol.Optional("voltage"): vol.Coerce(float),
        vol.Optional("minimum_current"): vol.Coerce(int),
        vol.Optional("maximum_current"): vol.Coerce(int),
        vol.Optional("reserve_w"): vol.Coerce(float),
        vol.Optional("start_after_s"): vol.Coerce(int),
        vol.Optional("stop_after_s"): vol.Coerce(int),
    }
)
SESSIONS_SCHEMA = vol.Schema({vol.Required("charger_id"): cv.string, vol.Optional("since"): cv.string})


def slug(text: str) -> str:
    """The same rule as the Swift app, so the plan sensor's name needs no handshake."""
    return re.sub(r"[^a-z0-9]+", "_", text.lower()).strip("_")


def plan_entity_id(charger_id: str) -> str:
    return f"sensor.hisingen_home_charging_plan_{slug(charger_id)}"


def solar_entity_id(charger_id: str) -> str:
    return f"sensor.hisingen_home_charging_solar_{slug(charger_id)}"


def _stamp(state: Any) -> datetime | None:
    if state is None:
        return None
    return getattr(state, "last_reported", None) or state.last_updated


def _number(state: Any, *, scale_from: dict[str, float] | None = None) -> float | None:
    if state is None or state.state in ("unavailable", "unknown", ""):
        return None
    try:
        value = float(state.state)
    except ValueError:
        return None
    unit = state.attributes.get("unit_of_measurement")
    if scale_from and unit in scale_from:
        value *= scale_from[unit]
    return value


async def async_setup_runtime(hass: HomeAssistant, config: dict[str, Any]) -> bool:
    runtime = Runtime(hass)
    hass.data[DOMAIN] = runtime
    await runtime.async_start()
    return True


class Runtime:
    def __init__(self, hass: HomeAssistant) -> None:
        self.hass = hass
        self._store: Store = Store(hass, STORE_VERSION, STORE_KEY)
        self.chargers: dict[str, dict[str, Any]] = {}
        self.plans: dict[str, engine.Plan] = {}
        self.recorders: dict[str, SessionRecorder] = {}
        self.solar: dict[str, tuple[solar.SolarSetup, solar.SolarState]] = {}
        self._listeners: dict[str, Any] = {}
        self._unsubscribers: list[Any] = []
        self._prices: dict[tuple[str, str | None], tuple[datetime, list[planner.PriceSlot]]] = {}
        # One lock per charger: a slow call for one charger must not queue the others behind it.
        self._locks: dict[str, asyncio.Lock] = {}
        # The last payload handed to the store, so an idle tick writes nothing.
        self._last_saved: str | None = None

    def _lock_for(self, charger_id: str) -> asyncio.Lock:
        return self._locks.setdefault(charger_id, asyncio.Lock())

    # -- lifecycle -----------------------------------------------------------------------------

    async def async_start(self) -> None:
        data = await self._store.async_load() or {}
        self.chargers = dict(data.get("chargers", {}))
        for charger_id, raw in data.get("plans", {}).items():
            try:
                self.plans[charger_id] = engine.Plan.from_dict(raw)
            except (KeyError, ValueError, TypeError):
                _LOGGER.warning("Dropping an unreadable saved plan for %s", charger_id)
        for charger_id, raw in data.get("recorders", {}).items():
            try:
                self.recorders[charger_id] = SessionRecorder.from_dict(charger_id, raw)
            except (KeyError, ValueError, TypeError):
                self.recorders[charger_id] = SessionRecorder(charger_id)
        for charger_id, raw in data.get("solar", {}).items():
            try:
                self.solar[charger_id] = (
                    solar.SolarSetup.from_dict(raw["setup"]), solar.SolarState.from_dict(raw.get("state", {}))
                )
            except (KeyError, ValueError, TypeError):
                _LOGGER.warning("Dropping an unreadable solar setup for %s", charger_id)
        self._register_services()
        for charger_id in self.chargers:
            self._listen(charger_id)
            self._publish(charger_id)
        self._unsubscribers.append(async_track_time_interval(self.hass, self._on_tick, TICK))
        stop = self.hass.bus.async_listen_once(EVENT_HOMEASSISTANT_STOP, self._on_stop)
        if stop is not None:
            self._unsubscribers.append(stop)
        if self.hass.is_running:
            self.hass.async_create_task(self._evaluate_all())
        else:
            started = self.hass.bus.async_listen_once(
                EVENT_HOMEASSISTANT_STARTED, lambda _event: self.hass.async_create_task(self._evaluate_all())
            )
            if started is not None:
                self._unsubscribers.append(started)

    async def _on_stop(self, _event: Event) -> None:
        await self.async_stop()

    async def async_stop(self) -> None:
        """Drop every listener and the tick, then write the final state."""
        for unsubscribe in self._listeners.values():
            unsubscribe()
        self._listeners.clear()
        for unsubscribe in self._unsubscribers:
            unsubscribe()
        self._unsubscribers.clear()
        await self._save_now()

    def _snapshot_for_save(self) -> dict[str, Any]:
        return {
            "chargers": self.chargers,
            "plans": {cid: plan.to_dict() for cid, plan in self.plans.items()},
            "recorders": {cid: recorder.to_dict() for cid, recorder in self.recorders.items()},
            "solar": {cid: {"setup": setup.to_dict(), "state": state.to_dict()} for cid, (setup, state) in self.solar.items()},
        }

    @staticmethod
    def _fingerprint(payload: dict[str, Any]) -> str:
        # Exclude per-tick `updated_at` timestamps from active plans so idle ticks while
        # waiting for a scheduled window do not rewrite `.storage` every minute.
        normalized = dict(payload)
        plans = payload.get("plans")
        if isinstance(plans, dict):
            normalized["plans"] = {
                cid: {k: v for k, v in plan.items() if k != "updated_at"} if isinstance(plan, dict) else plan
                for cid, plan in plans.items()
            }
        return json.dumps(normalized, sort_keys=True, default=str)

    def _save_soon(self) -> None:
        """Schedule a write only when something changed since the last one.

        Every tick re-evaluates every charger, so an unconditional write rewrote the whole JSON
        store once a minute while nothing was happening, which wears flash on a Raspberry Pi.
        """
        payload = self._snapshot_for_save()
        fingerprint = self._fingerprint(payload)
        if fingerprint == self._last_saved:
            return
        self._last_saved = fingerprint
        self._store.async_delay_save(self._snapshot_for_save, 5)

    async def _save_now(self) -> None:
        payload = self._snapshot_for_save()
        self._last_saved = self._fingerprint(payload)
        await self._store.async_save(payload)

    # -- listeners -----------------------------------------------------------------------------

    def _listen(self, charger_id: str) -> None:
        if charger_id in self._listeners:
            self._listeners.pop(charger_id)()
        entities = [e for e in self.chargers[charger_id]["entities"].values() if e]
        if not entities:
            return

        @callback
        def _changed(_event: Event) -> None:
            self.hass.async_create_task(self._evaluate(charger_id))

        self._listeners[charger_id] = async_track_state_change_event(self.hass, entities, _changed)

    async def _on_tick(self, _now: datetime) -> None:
        await self._evaluate_all()

    async def _evaluate_all(self) -> None:
        charger_ids = list(self.chargers)
        if not charger_ids:
            return
        await asyncio.gather(*(self._evaluate(cid) for cid in charger_ids), return_exceptions=True)

    # -- reading the charger -------------------------------------------------------------------

    def _read(self, entities: dict[str, str]) -> tuple[engine.ChargerSnapshot, engine.BatteryReading, datetime | None]:

        def state(key: str) -> Any:
            entity_id = entities.get(key)
            return self.hass.states.get(entity_id) if entity_id else None

        status_state = state("charging_state")
        energy_state = state("session_energy")
        snapshot = engine.ChargerSnapshot(
            status=None if status_state is None else status_state.state,
            power_kw=_number(state("power"), scale_from={"W": 0.001}),
            energy_kwh=_number(energy_state, scale_from={"Wh": 0.001}),
            timestamp=_stamp(status_state),
        )
        battery_state = state("vehicle_battery")
        percent = _number(battery_state)
        battery = engine.BatteryReading(
            percent=percent if battery_state is not None and battery_state.attributes.get("unit_of_measurement") == "%" else None,
            timestamp=_stamp(battery_state),
        )
        return snapshot, battery, _stamp(energy_state)

    def _history_rates(self, charger_id: str) -> list[float]:
        recorder = self.recorders.get(charger_id)
        if recorder is None:
            return []
        rates = (session_average_power_kw(record) for record in recorder.completed[-5:])
        return [rate for rate in rates if rate]

    # -- prices --------------------------------------------------------------------------------

    async def _slots(self, charger_id: str, home: str | None, deadline: datetime, now: datetime) -> list[planner.PriceSlot]:
        key = (charger_id, home)
        cached = self._prices.get(key)
        local_hour = dt_util.as_local(now).hour
        covers = bool(cached) and bool(cached[1]) and cached[1][-1].end >= deadline
        stale = cached is None or now - cached[0] > PRICE_REFRESH
        # Tomorrow's prices appear in the afternoon: look again every few minutes until they do.
        waiting_for_tomorrow = cached is not None and not covers and local_hour >= 13 and now - cached[0] > timedelta(minutes=5)
        if cached and not stale and not waiting_for_tomorrow:
            return cached[1]
        if not self.hass.services.has_service("tibber", "get_prices"):
            return cached[1] if cached else []
        fmt = "%Y-%m-%d %H:%M:%S"
        data = {
            "start": dt_util.as_local(now - timedelta(minutes=30)).strftime(fmt),
            "end": dt_util.as_local(deadline + timedelta(hours=1)).strftime(fmt),
        }
        try:
            response = await asyncio.wait_for(
                self.hass.services.async_call("tibber", "get_prices", data, blocking=True, return_response=True),
                SERVICE_TIMEOUT,
            )
        except Exception:  # noqa: BLE001 - any failure, a timeout included, leaves the last prices in place
            _LOGGER.warning("tibber.get_prices failed; keeping the last prices", exc_info=True)
            return cached[1] if cached else []
        slots = self._parse_prices(response, home)
        if slots:
            self._prices[key] = (now, slots)
            return slots
        return cached[1] if cached else []

    @staticmethod
    def _parse_prices(response: Any, home: str | None) -> list[planner.PriceSlot]:
        prices = (response or {}).get("prices") if isinstance(response, dict) else None
        if not isinstance(prices, dict) or not prices:
            return []
        key = home if home in prices else sorted(prices)[0]
        points: list[tuple[datetime, float]] = []
        for entry in prices.get(key) or []:
            start = dt_util.parse_datetime(str(entry.get("start_time", "")))
            try:
                price = float(entry["price"])
            except (KeyError, TypeError, ValueError):
                continue
            if start is not None:
                points.append((dt_util.as_utc(start), price))
        return planner.slots_from_points(points)

    def _schedule_slots(self, spec: dict[str, Any], deadline: datetime, now: datetime) -> list[planner.PriceSlot]:
        """Prices from a sensor or time bands. Raises ``schedules.ScheduleProblem``."""
        currency = self.hass.config.currency
        if spec["source"] == schedules.SOURCE_SENSOR:
            entity_id = spec.get("entity_id")
            state = self.hass.states.get(entity_id) if entity_id else None
            if state is None or state.state in ("unavailable", "unknown"):
                raise schedules.ScheduleProblem(f"Home Assistant has no prices from {entity_id or 'a price sensor'}.")
            return schedules.sensor_slots(dict(state.attributes), currency)
        named = str(spec.get("currency") or "").upper()
        if named and currency and named != currency.upper():
            raise schedules.ScheduleProblem(
                f"The time bands are priced in {named} but Home Assistant is set to {currency}."
            )
        zone = ZoneInfo(getattr(self.hass.config, "time_zone", None) or "UTC")
        return schedules.band_slots(
            schedules.parse_bands(spec.get("bands")), zone, now - timedelta(minutes=30), deadline + timedelta(hours=1)
        )

    async def _prices_for(
        self, charger_id: str, spec: dict[str, Any] | None, home: str | None, deadline: datetime, now: datetime
    ) -> list[planner.PriceSlot]:
        if spec is None:
            return await self._slots(charger_id, home, deadline, now)
        try:
            return self._schedule_slots(spec, deadline, now)
        except schedules.ScheduleProblem as problem:
            # A plan already running says prices are missing and still meets its deadline.
            _LOGGER.warning("Price schedule for %s cannot be read: %s", charger_id, problem)
            return []

    @staticmethod
    def _spec(price: dict[str, Any] | None) -> dict[str, Any] | None:
        """The stored form of a plan's price source; ``None`` is Tibber."""
        price = price or {}
        source = price.get("source") or schedules.SOURCE_TIBBER
        if source == schedules.SOURCE_TIBBER:
            return None
        if source not in schedules.SOURCES:
            raise ServiceValidationError(f"Unknown price source '{source}'.")
        return {key: price[key] for key in ("source", "entity_id", "bands", "currency") if price.get(key) is not None}

    def _check_spec(self, spec: dict[str, Any] | None, deadline: datetime, now: datetime) -> None:
        """Refuse a price source up front, while someone is there to fix it."""
        if spec is None:
            return
        try:
            self._schedule_slots(spec, deadline, now)
        except schedules.ScheduleProblem as problem:
            raise ServiceValidationError(str(problem)) from problem

    @staticmethod
    def _source_name(spec: dict[str, Any] | None) -> str:
        if spec is None:
            return PRICE_SOURCE
        return spec.get("entity_id") or PRICE_SOURCE if spec["source"] == schedules.SOURCE_SENSOR else BANDS_SOURCE

    def _source_for(self, charger_id: str) -> str:
        return self._source_name(self.chargers.get(charger_id, {}).get("price"))

    # -- evaluation ----------------------------------------------------------------------------

    async def _evaluate(self, charger_id: str) -> None:
        async with self._lock_for(charger_id):
            if charger_id not in self.chargers:
                return
            now = dt_util.utcnow()
            snapshot, battery, energy_stamp = self._read(self.chargers[charger_id]["entities"])
            recorder = self.recorders.setdefault(charger_id, SessionRecorder(charger_id))
            recorder.observe(energy_stamp or now, snapshot.status, snapshot.energy_kwh, snapshot.power_kw, battery.percent)
            recorder.tick(now, snapshot.status)

            plan = self.plans.get(charger_id)
            if plan is not None and plan.phase not in TERMINAL_PHASES:
                entry = self.chargers[charger_id]
                slots = await self._prices_for(
                    charger_id, entry.get("price"), entry.get("tibber_home"), plan.deadline, now
                )
                result = engine.step(plan, snapshot, battery, slots, now, self._history_rates(charger_id))
                if result.command:
                    await self._send(charger_id, result.command)
            await self._follow_sun(charger_id, now)
            self._publish(charger_id)
            self._save_soon()

    # -- solar charging ------------------------------------------------------------------------

    async def _follow_sun(self, charger_id: str, now: datetime) -> None:
        if charger_id not in self.solar:
            return
        setup, state = self.solar[charger_id]
        plan = self.plans.get(charger_id)
        if plan is not None and plan.phase not in TERMINAL_PHASES:
            # A plan has a deadline to meet, so it gets the charger and its full current.
            state.status = solar.STATUS_PLAN
            state.surplus_since = state.deficit_since = None
            action = solar.release(setup, state)
        else:
            action = solar.step(setup, state, self._solar_reading(charger_id, setup, now), now)
        if action is not None:
            solar.attempted(state, now, action)
            if await self._apply_solar(charger_id, setup, action):
                solar.applied(state, action)
        self._publish_solar(charger_id)

    def _solar_reading(self, charger_id: str, setup: solar.SolarSetup, now: datetime) -> solar.Reading:
        entities = self.chargers[charger_id]["entities"]

        def watts(entity_id: str | None, *, must_be_fresh: bool) -> float | None:
            state = self.hass.states.get(entity_id) if entity_id else None
            stamp = _stamp(state)
            if must_be_fresh and (stamp is None or now - stamp > solar.FRESH_FOR):
                return None
            return _number(state, scale_from={"kW": 1000.0, "MW": 1_000_000.0})

        grid = watts(setup.grid_power, must_be_fresh=True)
        if grid is not None and setup.grid_export:
            export = watts(setup.grid_export, must_be_fresh=True)
            grid = None if export is None else grid - export
        status = self.hass.states.get(entities.get("charging_state") or "")
        # A steady charger power need not be reported again, so its age says nothing.
        return solar.Reading(None if status is None else status.state,
                             watts(entities.get("power"), must_be_fresh=False), grid)

    async def _apply_solar(self, charger_id: str, setup: solar.SolarSetup, action: solar.Action) -> bool:
        if action.limit_a is not None:
            if setup.limiter == solar.LIMITER_EASEE:
                domain, service = "easee", "set_charger_dynamic_limit"
                data: dict[str, Any] = {"charger_id": setup.limiter_target, "current": action.limit_a}
            else:
                domain, service = "number", "set_value"
                data = {"entity_id": setup.limiter_target, "value": action.limit_a}
            try:
                await asyncio.wait_for(self.hass.services.async_call(domain, service, data, blocking=True), SERVICE_TIMEOUT)
            except Exception:  # noqa: BLE001 - the next tick tries again
                _LOGGER.warning("%s.%s for %s failed", domain, service, charger_id, exc_info=True)
                return False
        return await self._send(charger_id, action.switch) if action.switch else True

    def _publish_solar(self, charger_id: str) -> None:
        entry = self.solar.get(charger_id)
        now = dt_util.utcnow()
        if entry is None:
            status, attributes = solar.STATUS_OFF, {"updated_at": now.isoformat()}
        else:
            setup, state = entry
            status = state.status
            stamps = [
                _stamp(self.hass.states.get(entity_id))
                for entity_id in (setup.grid_power, setup.grid_export) if entity_id
            ]
            attributes = {
                "surplus_w": None if state.surplus_w is None else round(state.surplus_w), "limit_a": state.limit_a,
                "controller": "plan" if status == solar.STATUS_PLAN else "solar",
                "limiter": setup.limiter, "limiter_target": setup.limiter_target,
                "maximum_current": setup.maximum_current,
                "requested_a": state.requested_a,
                "requested_at": state.requested_at.isoformat() if state.requested_at else None,
                "meter_entity": setup.grid_power,
                # The older of the two meter readings, so a stuck export sensor shows.
                "meter_reported_at": None if not stamps or None in stamps else min(stamps).isoformat(),
                "updated_at": now.isoformat(),
            }
        attributes["charger_id"] = charger_id
        attributes["friendly_name"] = f"Hisingen solar charging {charger_id}"
        self.hass.states.async_set(solar_entity_id(charger_id), status, attributes)

    async def _svc_start_solar(self, call: ServiceCall) -> dict[str, Any]:
        data = dict(call.data)
        charger_id = data["charger_id"]
        async with self._lock_for(charger_id):
            entities = self.chargers.get(charger_id, {}).get("entities", {})
            if not entities.get("charging_state") or not entities.get("power"):
                raise ServiceValidationError("Pair this charger in Hisingen first, with a charging state and a power sensor.")
            options = {key: data[key] for key in data if key not in ("charger_id", "limiter") and data[key] is not None}
            setup = solar.SolarSetup(limiter=data["limiter"]["type"], limiter_target=data["limiter"]["target"], **options)
            problem = setup.problem()
            if problem is None and setup.limiter == solar.LIMITER_NUMBER and not entities.get("switch"):
                problem = "A number limit cannot pause the charger, so the charger also needs a switch."
            if problem is None and setup.limiter == solar.LIMITER_EASEE and not self.hass.services.has_service(
                "easee", "set_charger_dynamic_limit"
            ):
                problem = "The Easee integration is not loaded in Home Assistant."
            for entity_id in (setup.grid_power, setup.grid_export):
                if problem is None and entity_id and self.hass.states.get(entity_id) is None:
                    problem = f"Home Assistant has no entity {entity_id}."
            if problem:
                raise ServiceValidationError(problem)
            previous = self.solar.get(charger_id)
            self.solar[charger_id] = (setup, previous[1] if previous else solar.SolarState())
        await self._evaluate(charger_id)
        await self._save_now()
        return self._solar_response(charger_id)

    async def _svc_stop_solar(self, call: ServiceCall) -> dict[str, Any]:
        charger_id = call.data["charger_id"]
        async with self._lock_for(charger_id):
            if charger_id in self.solar:
                setup, state = self.solar[charger_id]
                action = solar.release(setup, state)
                if action is not None:
                    solar.attempted(state, dt_util.utcnow(), action)
                if action is not None and not await self._apply_solar(charger_id, setup, action):
                    raise ServiceValidationError("The charger did not accept its normal limit, so solar charging stays on. Try again.")
                del self.solar[charger_id]
            self._publish_solar(charger_id)
        await self._save_now()
        return self._solar_response(charger_id)

    async def _svc_rehearse(self, call: ServiceCall) -> dict[str, Any]:
        """A dry run. It reads the stored setup and state and sends nothing."""
        charger_id = call.data["charger_id"]
        entry = self.solar.get(charger_id)
        if entry is None:
            return {"scenarios": []}
        setup, state = entry
        plan = self.plans.get(charger_id)
        active = plan is not None and plan.phase not in TERMINAL_PHASES
        return {"scenarios": solar.rehearse(setup, state, dt_util.utcnow(), active)}

    def _solar_response(self, charger_id: str) -> dict[str, Any]:
        entry = self.solar.get(charger_id)
        if entry is None:
            return {"state": solar.STATUS_OFF}
        return {"state": entry[1].status, "limit_a": entry[1].limit_a}

    async def _send(self, charger_id: str, command: str) -> bool:
        entity_id = self.chargers[charger_id]["entities"].get("switch")
        if not entity_id:
            return False
        try:
            await asyncio.wait_for(
                self.hass.services.async_call("switch", command, {"entity_id": entity_id}, blocking=True),
                SERVICE_TIMEOUT,
            )
        except Exception:  # noqa: BLE001 - the engine retries with backoff and reports it unconfirmed
            _LOGGER.warning("switch.%s on %s failed", command, entity_id, exc_info=True)
            return False
        return True

    def _publish(self, charger_id: str) -> None:
        plan = self.plans.get(charger_id)
        currency = self.hass.config.currency
        if plan is None:
            state, attributes = PHASE_IDLE, {"charger_id": charger_id, "updated_at": dt_util.utcnow().isoformat()}
        else:
            state, attributes = plan.phase, plan.attributes(currency, self._source_for(charger_id))
        attributes["friendly_name"] = f"Hisingen charging plan {charger_id}"
        self.hass.states.async_set(plan_entity_id(charger_id), state, attributes)

    def _response(self, charger_id: str) -> dict[str, Any]:
        plan = self.plans.get(charger_id)
        if plan is None:
            return {"state": PHASE_IDLE, "attributes": {"charger_id": charger_id}}
        return {"state": plan.phase, "attributes": plan.attributes(self.hass.config.currency, self._source_for(charger_id))}

    # -- services ------------------------------------------------------------------------------

    def _register_services(self) -> None:
        def register(name: str, handler: Any, schema: vol.Schema) -> None:
            self.hass.services.async_register(DOMAIN, name, handler, schema=schema, supports_response=SupportsResponse.OPTIONAL)

        register("register_charger", self._svc_register, REGISTER_SCHEMA)
        register("submit_plan", self._svc_submit, PLAN_SCHEMA)
        register("preview_plan", self._svc_preview, PLAN_SCHEMA)
        register("cancel_plan", self._svc_cancel, CHARGER_ID)
        register("pause_plan", self._svc_pause, CHARGER_ID)
        register("resume_plan", self._svc_resume, CHARGER_ID)
        register("charge_now", self._svc_charge_now, CHARGER_ID)
        register("get_status", self._svc_status, CHARGER_ID)
        register("start_solar_charging", self._svc_start_solar, SOLAR_SCHEMA)
        register("stop_solar_charging", self._svc_stop_solar, CHARGER_ID)
        register("rehearse_solar_failure", self._svc_rehearse, CHARGER_ID)
        register("get_sessions", self._svc_sessions, SESSIONS_SCHEMA)

    def _upsert_charger(self, charger_id: str, entities: dict[str, str], tibber_home: str | None) -> None:
        entry = {"entities": dict(entities), "tibber_home": tibber_home}
        # Registering from the Mac names no price source, so a plan's choice stays.
        if (previous := self.chargers.get(charger_id, {}).get("price")) is not None:
            entry["price"] = previous
        self.chargers[charger_id] = entry
        self.recorders.setdefault(charger_id, SessionRecorder(charger_id))
        self._listen(charger_id)

    async def _svc_register(self, call: ServiceCall) -> dict[str, Any]:
        async with self._lock_for(call.data["charger_id"]):
            self._upsert_charger(call.data["charger_id"], call.data["charger"], call.data.get("tibber_home"))
        await self._save_now()
        await self._evaluate(call.data["charger_id"])
        return {"registered": True, "version": VERSION}

    def _build_plan(self, data: dict[str, Any], now: datetime) -> engine.Plan:
        deadline = dt_util.parse_datetime(data["deadline"])
        if deadline is None:
            raise ServiceValidationError("The deadline is not a valid date and time.")
        deadline = dt_util.as_utc(deadline)
        if deadline <= now:
            raise ServiceValidationError("The deadline has already passed.")
        if deadline - now > timedelta(days=14):
            raise ServiceValidationError("The deadline cannot be more than 14 days in the future.")
        vehicle = data.get("vehicle", {})
        fixed: list[dict[str, str]] = []
        previous_end = None
        for window in data.get("windows", []):
            start, end = dt_util.parse_datetime(window["start"]), dt_util.parse_datetime(window["end"])
            if start is None or end is None or start.tzinfo is None or end.tzinfo is None or end <= start:
                raise ServiceValidationError("A charging time is not a valid period.")
            start, end = dt_util.as_utc(start), dt_util.as_utc(end)
            if (previous_end is not None and start < previous_end) or end > deadline:
                raise ServiceValidationError("Charging times must be in order and end by the deadline.")
            previous_end = end
            fixed.append({"start": start.isoformat(), "end": end.isoformat()})
        return engine.Plan(
            fixed_windows=fixed, minimum_percent=data.get("minimum_percent"),
            plan_id=data["plan_id"], charger_id=data["charger_id"], target_type=data["target"]["type"],
            target_value=float(data["target"]["value"]), deadline=deadline, time_zone=data["time_zone"],
            usable_capacity_kwh=float(vehicle.get("usable_capacity_kwh", 0) or 0),
            loss_factor=float(vehicle.get("charging_loss_factor", 1.1) or 1.1),
            rate_hint_kw=float(data["rate_hint_kw"]), created_at=now,
        )

    def _validate_target(self, plan: engine.Plan, entities: dict[str, str], battery: engine.BatteryReading, now: datetime) -> None:
        if plan.target_type != TARGET_REACH_PERCENT:
            return
        if not entities.get("vehicle_battery"):
            raise ServiceValidationError("Reach a percentage needs a battery sensor in Home Assistant, and none is configured.")
        if not battery.is_fresh(now):
            raise ServiceValidationError("The battery sensor has not updated recently, so a percentage plan cannot be trusted.")
        if plan.usable_capacity_kwh <= 0:
            raise ServiceValidationError("The usable battery capacity is needed to plan a percentage.")

    async def _svc_submit(self, call: ServiceCall) -> dict[str, Any]:
        data = dict(call.data)
        charger_id = data["charger_id"]
        async with self._lock_for(charger_id):
            now = dt_util.utcnow()
            plan = self._build_plan(data, now)
            snapshot, battery, _ = self._read(data["charger"])
            self._validate_target(plan, data["charger"], battery, now)
            spec = self._spec(data.get("price"))
            self._check_spec(spec, plan.deadline, now)
            self._upsert_charger(charger_id, data["charger"], (data.get("price") or {}).get("tibber_home"))
            self.chargers[charger_id].pop("price", None)
            if spec is not None:
                self.chargers[charger_id]["price"] = spec
            # Progress counts from now: the counter's current value is the baseline.
            plan.last_energy = snapshot.energy_kwh
            self.plans[charger_id] = plan
        return await self._apply_plan_change(charger_id)

    async def _svc_preview(self, call: ServiceCall) -> dict[str, Any]:
        data = dict(call.data)
        charger_id = data["charger_id"]
        async with self._lock_for(charger_id):
            now = dt_util.utcnow()
            plan = self._build_plan(data, now)
            snapshot, battery, _ = self._read(data["charger"])
            self._validate_target(plan, data["charger"], battery, now)
            plan.last_energy = snapshot.energy_kwh
            spec = self._spec(data.get("price"))
            self._check_spec(spec, plan.deadline, now)
            slots = await self._prices_for(
                charger_id, spec, (data.get("price") or {}).get("tibber_home"), plan.deadline, now
            )
            engine.step(plan, snapshot, battery, slots, now, self._history_rates(charger_id))
        return {
            "state": plan.phase,
            "attributes": plan.attributes(self.hass.config.currency, self._source_name(spec)),
        }

    async def _svc_cancel(self, call: ServiceCall) -> dict[str, Any]:
        charger_id = call.data["charger_id"]
        async with self._lock_for(charger_id):
            plan = self.plans.get(charger_id)
            if plan is not None and plan.phase not in TERMINAL_PHASES:
                plan.phase = PHASE_CANCELLED
                plan.windows = []
                plan.override = False
                plan.updated_at = dt_util.utcnow()
        self._publish(charger_id)
        await self._save_now()
        return self._response(charger_id)

    async def _svc_pause(self, call: ServiceCall) -> dict[str, Any]:
        charger_id = call.data["charger_id"]
        async with self._lock_for(charger_id):
            plan = self._active_plan(charger_id)
            plan.hold = True
            plan.override = False
        return await self._apply_plan_change(charger_id)

    async def _svc_resume(self, call: ServiceCall) -> dict[str, Any]:
        charger_id = call.data["charger_id"]
        async with self._lock_for(charger_id):
            plan = self._active_plan(charger_id)
            plan.hold = False
            plan.last_command = None
        return await self._apply_plan_change(charger_id)

    async def _svc_charge_now(self, call: ServiceCall) -> dict[str, Any]:
        charger_id = call.data["charger_id"]
        async with self._lock_for(charger_id):
            plan = self._active_plan(charger_id)
            plan.override = True
            plan.hold = False
            plan.last_command = None
        return await self._apply_plan_change(charger_id)

    async def _apply_plan_change(self, charger_id: str) -> dict[str, Any]:
        await self._evaluate(charger_id)
        await self._save_now()
        return self._response(charger_id)

    def _active_plan(self, charger_id: str) -> engine.Plan:
        plan = self.plans.get(charger_id)
        if plan is None or plan.phase in TERMINAL_PHASES:
            raise ServiceValidationError("There is no plan running for this charger.")
        return plan

    async def _svc_status(self, call: ServiceCall) -> dict[str, Any]:
        charger_id = call.data["charger_id"]
        self._publish(charger_id)
        return {**self._response(charger_id), "version": VERSION}

    async def _svc_sessions(self, call: ServiceCall) -> dict[str, Any]:
        recorder = self.recorders.get(call.data["charger_id"])
        since = dt_util.parse_datetime(call.data["since"]) if call.data.get("since") else None
        if since is not None:
            since = dt_util.as_utc(since)
        records = recorder.sessions_since(since) if recorder else []
        return {"sessions": records, "version": VERSION}
