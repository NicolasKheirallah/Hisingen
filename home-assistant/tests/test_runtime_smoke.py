"""Drives the Home Assistant glue (``runtime.py``) against a fake Home Assistant.

Home Assistant is not installed in CI, so the few modules the glue imports are replaced with small
stand-ins. This does not prove the glue works inside a real Home Assistant, which is on the live
checklist; it proves the glue wires the tested engine, planner and recorder together correctly:
services answer with the sensor's own fields, a restart reads the charger before it commands, and a
pause survives the restart.
"""
from __future__ import annotations

import asyncio
import sys
import types
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))

T0 = datetime(2026, 11, 16, 18, 0, tzinfo=timezone.utc)


class Clock:
    now = T0


class FakeState:
    def __init__(self, state: str, attributes: dict[str, Any] | None, stamp: datetime) -> None:
        self.state = state
        self.attributes = attributes or {}
        self.last_updated = stamp
        self.last_reported = stamp


class ServiceValidationError(Exception):
    pass


def _install_stubs() -> None:
    """Minimal stand-ins for the handful of Home Assistant and voluptuous names runtime.py imports."""
    vol = types.ModuleType("voluptuous")

    class Schema:
        def __init__(self, schema: Any, extra: Any = None) -> None:
            self.schema = schema

        def __call__(self, data: Any) -> Any:
            return data

    vol.Schema = Schema
    vol.Required = lambda key, **_: key
    vol.Optional = lambda key, **kwargs: key
    vol.In = lambda values: (lambda value: value)
    vol.Coerce = lambda kind: kind
    vol.Any = lambda *args: args
    vol.ALLOW_EXTRA = 1
    sys.modules["voluptuous"] = vol

    ha = types.ModuleType("homeassistant")
    const = types.ModuleType("homeassistant.const")
    const.EVENT_HOMEASSISTANT_STARTED = "homeassistant_started"
    const.EVENT_HOMEASSISTANT_STOP = "homeassistant_stop"
    core = types.ModuleType("homeassistant.core")
    core.Event = object
    core.HomeAssistant = object
    core.ServiceCall = object

    class SupportsResponse:
        OPTIONAL = "optional"

    core.SupportsResponse = SupportsResponse
    core.callback = lambda func: func
    exceptions = types.ModuleType("homeassistant.exceptions")
    exceptions.ServiceValidationError = ServiceValidationError
    helpers = types.ModuleType("homeassistant.helpers")
    cv = types.ModuleType("homeassistant.helpers.config_validation")
    cv.entity_id = str
    cv.string = str
    helpers.config_validation = cv
    event = types.ModuleType("homeassistant.helpers.event")
    event.async_track_state_change_event = lambda hass, entities, action: (
        lambda: hass.unsubscribed.append("state"))
    event.async_track_time_interval = lambda hass, action, interval: (
        lambda: hass.unsubscribed.append("tick"))
    storage = types.ModuleType("homeassistant.helpers.storage")

    class Store:
        saved: dict[str, Any] | None = None

        def __init__(self, hass: Any, version: int, key: str) -> None:
            self.hass = hass

        async def async_load(self) -> Any:
            return self.hass.persisted

        async def async_save(self, data: Any) -> None:
            self.hass.persisted = _roundtrip(data)

        def async_delay_save(self, data_func: Any, delay: float = 0) -> None:
            self.hass.delayed_saves += 1
            self.hass.persisted = _roundtrip(data_func())

    storage.Store = Store
    util = types.ModuleType("homeassistant.util")
    dt = types.ModuleType("homeassistant.util.dt")
    dt.utcnow = lambda: Clock.now
    dt.as_local = lambda moment: moment
    dt.as_utc = lambda moment: moment.astimezone(timezone.utc)
    dt.parse_datetime = lambda text: datetime.fromisoformat(text) if text else None
    util.dt = dt
    for name, module in {
        "homeassistant": ha, "homeassistant.const": const, "homeassistant.core": core,
        "homeassistant.exceptions": exceptions, "homeassistant.helpers": helpers,
        "homeassistant.helpers.config_validation": cv, "homeassistant.helpers.event": event,
        "homeassistant.helpers.storage": storage, "homeassistant.util": util, "homeassistant.util.dt": dt,
    }.items():
        sys.modules[name] = module


def _roundtrip(data: Any) -> Any:
    import json

    return json.loads(json.dumps(data))


_install_stubs()

from custom_components.hisingen_home_charging import runtime as runtime_module  # noqa: E402


class FakeHass:
    def __init__(self) -> None:
        self.persisted: Any = None
        self.delayed_saves = 0
        self.hang_switch = False
        self.unsubscribed: list[str] = []
        self.states_table: dict[str, FakeState] = {}
        self.published: dict[str, tuple[str, dict[str, Any]]] = {}
        self.calls: list[tuple[str, str, dict[str, Any]]] = []
        self.registered: dict[str, Any] = {}
        self.is_running = False
        self.config = types.SimpleNamespace(currency="SEK")
        self.tibber_prices: list[tuple[datetime, float]] = []
        self.states = types.SimpleNamespace(get=self.states_table.get, async_set=self._publish)
        self.services = types.SimpleNamespace(
            has_service=lambda domain, name: (domain, name) == ("tibber", "get_prices"),
            async_call=self._call, async_register=self._register,
        )
        self.bus = types.SimpleNamespace(async_listen_once=lambda *_: None)

    def _publish(self, entity_id: str, state: str, attributes: dict[str, Any]) -> None:
        self.published[entity_id] = (state, attributes)

    def _register(self, domain: str, name: str, handler: Any, **_: Any) -> None:
        self.registered[name] = handler

    async def _call(self, domain: str, service: str, data: dict[str, Any], blocking: bool = False,
                    return_response: bool = False) -> Any:
        self.calls.append((domain, service, data))
        if domain == "switch" and self.hang_switch:
            await asyncio.sleep(30)
        if (domain, service) == ("tibber", "get_prices"):
            return {"prices": {"Home": [{"start_time": t.isoformat(), "price": p} for t, p in self.tibber_prices]}}
        return None

    def async_create_task(self, coro: Any) -> Any:
        return asyncio.ensure_future(coro)

    def set_charger(self, status: str, power: float = 0.0, energy: float = 0.0, stamp: datetime | None = None) -> None:
        at = stamp or Clock.now
        self.states_table["sensor.nx1_charging_state"] = FakeState(status, {}, at)
        self.states_table["sensor.nx1_power"] = FakeState(str(power), {"unit_of_measurement": "kW"}, at)
        self.states_table["sensor.nx1_energy"] = FakeState(str(energy), {"unit_of_measurement": "kWh"}, at)
        self.states_table["switch.nx1_charging"] = FakeState("on" if status in ("charging", "lb_waiting", "ev_waiting") else "off", {}, at)

    def switch_commands(self) -> list[str]:
        return [service for domain, service, _ in self.calls if domain == "switch"]


class Call:
    def __init__(self, data: dict[str, Any]) -> None:
        self.data = data


def plan_data(deadline_minutes: float = 600, target: float = 18.0) -> dict[str, Any]:
    return {
        "plan_id": "plan-1", "charger_id": "NX1",
        "charger": {"switch": "switch.nx1_charging", "charging_state": "sensor.nx1_charging_state",
                    "power": "sensor.nx1_power", "session_energy": "sensor.nx1_energy"},
        "target": {"type": "add_kwh", "value": target}, "deadline": (T0 + timedelta(minutes=deadline_minutes)).isoformat(),
        "time_zone": "Europe/Stockholm", "vehicle": {"usable_capacity_kwh": 75, "charging_loss_factor": 1.1},
        "price": {"tibber_home": None, "network_fee_ore_per_kwh": 0}, "rate_hint_kw": 7.2,
    }


def cheap_now() -> list[tuple[datetime, float]]:
    return [(T0 + timedelta(minutes=15 * i), 0.2 if i < 12 else 2.0) for i in range(44)]


def run(coro: Any) -> Any:
    return asyncio.run(coro)


class RuntimeSmokeTests(unittest.TestCase):
    def setUp(self) -> None:
        Clock.now = T0
        self.hass = FakeHass()
        self.hass.tibber_prices = cheap_now()

    async def start(self) -> runtime_module.Runtime:
        runtime = runtime_module.Runtime(self.hass)
        await runtime.async_start()
        return runtime

    def test_submit_answers_with_the_sensor_fields_and_starts_the_charger_once(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            response = await runtime._svc_submit(Call(plan_data()))
            self.assertIn(response["state"], {"scheduled", "charging"})
            attributes = response["attributes"]
            self.assertEqual(attributes["plan_id"], "plan-1")
            self.assertEqual(attributes["target"], {"type": "add_kwh", "value": 18.0})
            self.assertTrue(attributes["windows"])
            self.assertEqual(attributes["currency"], "SEK")
            self.assertEqual(self.hass.switch_commands(), ["turn_on"])
            # The same words land on the sensor Hisingen reads.
            sensor = self.hass.published["sensor.hisingen_home_charging_plan_nx1"]
            self.assertEqual(sensor[0], response["state"])
        run(scenario())

    def test_a_restart_reads_the_charger_before_commanding_and_sends_nothing_it_already_obeyed(self):
        async def scenario():
            self.hass.set_charger("connected")
            first = await self.start()
            await first._svc_submit(Call(plan_data()))
            self.assertEqual(self.hass.switch_commands(), ["turn_on"])
            # Home Assistant restarts. The charger obeyed while it was down.
            Clock.now = T0 + timedelta(minutes=5)
            self.hass.set_charger("charging", power=7.2, energy=0.6)
            before = len(self.hass.switch_commands())
            second = await self.start()
            await second._evaluate("NX1")
            self.assertEqual(len(self.hass.switch_commands()), before)
            self.assertEqual(self.hass.published["sensor.hisingen_home_charging_plan_nx1"][0], "charging")
            self.assertAlmostEqual(second.plans["NX1"].delivered_kwh, 0.6, places=3)
        run(scenario())

    def test_a_charger_not_yet_loaded_after_a_restart_is_never_commanded(self):
        async def scenario():
            self.hass.set_charger("connected")
            first = await self.start()
            await first._svc_submit(Call(plan_data()))
            self.hass.calls.clear()
            self.hass.states_table.clear()    # the integration has not loaded its entities yet
            second = await self.start()
            await second._evaluate("NX1")
            self.assertEqual(self.hass.switch_commands(), [])
            self.assertEqual(self.hass.published["sensor.hisingen_home_charging_plan_nx1"][0], "attention")
        run(scenario())

    def test_pause_holds_across_a_restart_and_resume_releases_it(self):
        async def scenario():
            self.hass.set_charger("charging", power=7.2, energy=1.0)
            first = await self.start()
            await first._svc_submit(Call(plan_data()))
            await first._svc_pause(Call({"charger_id": "NX1"}))
            self.assertIn("turn_off", self.hass.switch_commands())
            self.hass.calls.clear()
            Clock.now = T0 + timedelta(minutes=2)
            self.hass.set_charger("connected", power=0, energy=1.0)
            second = await self.start()
            await second._evaluate("NX1")
            self.assertEqual(self.hass.switch_commands(), [])
            self.assertEqual(self.hass.published["sensor.hisingen_home_charging_plan_nx1"][0], "holding")
            await second._svc_resume(Call({"charger_id": "NX1"}))
            self.assertEqual(self.hass.switch_commands(), ["turn_on"])
        run(scenario())

    def test_preview_does_not_register_a_charger_or_send_a_command(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            data = plan_data()
            response = await runtime._svc_preview(Call(data))
            self.assertTrue(response["attributes"]["windows"])
            self.assertNotIn("NX1", runtime.chargers)
            self.assertNotIn("NX1", runtime._listeners)
            self.assertNotIn("NX1", runtime.plans)
            self.assertEqual(self.hass.switch_commands(), [])
        run(scenario())

    def test_preview_and_invalid_submit_preserve_live_mapping_and_listener(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            await runtime._svc_submit(Call(plan_data()))
            listener = runtime._listeners["NX1"]
            plan = runtime.plans["NX1"]
            data = plan_data()
            data["charger"]["switch"] = "switch.replacement"
            await runtime._svc_preview(Call(data))
            data["target"] = {"type": "reach_percent", "value": 80.0}
            with self.assertRaises(ServiceValidationError):
                await runtime._svc_submit(Call(data))
            self.assertEqual(runtime.chargers["NX1"]["entities"], plan_data()["charger"])
            self.assertIs(runtime._listeners["NX1"], listener)
            self.assertIs(runtime.plans["NX1"], plan)
        run(scenario())

    def test_a_percentage_plan_without_a_fresh_battery_sensor_is_refused(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            data = plan_data()
            data["target"] = {"type": "reach_percent", "value": 80.0}
            with self.assertRaises(ServiceValidationError):
                await runtime._svc_submit(Call(data))
            data["charger"]["vehicle_battery"] = "sensor.polestar_battery"
            self.hass.states_table["sensor.polestar_battery"] = FakeState(
                "62", {"unit_of_measurement": "%"}, T0 - timedelta(hours=3))
            with self.assertRaises(ServiceValidationError):
                await runtime._svc_submit(Call(data))
            self.hass.states_table["sensor.polestar_battery"] = FakeState("62", {"unit_of_measurement": "%"}, T0)
            response = await runtime._svc_submit(Call(data))
            self.assertEqual(response["attributes"]["target"]["type"], "reach_percent")
        run(scenario())

    def test_finished_sessions_are_recorded_while_no_plan_exists_and_survive_a_restart(self):
        async def scenario():
            self.hass.set_charger("connected", energy=0.0)
            runtime = await self.start()
            await runtime._svc_register(Call({"charger_id": "NX1", "charger": plan_data()["charger"]}))
            for minute in range(1, 61):
                Clock.now = T0 + timedelta(minutes=minute)
                self.hass.set_charger("charging", power=7.2, energy=round(0.12 * minute, 4))
                await runtime._evaluate("NX1")
            Clock.now = T0 + timedelta(minutes=61)
            self.hass.set_charger("finished", power=0, energy=7.2)
            await runtime._evaluate("NX1")
            Clock.now = T0 + timedelta(minutes=120)
            self.hass.set_charger("finished", power=0, energy=7.2)
            await runtime._evaluate("NX1")
            restarted = await self.start()
            response = await restarted._svc_sessions(Call({"charger_id": "NX1"}))
            self.assertEqual(len(response["sessions"]), 1)
            session = response["sessions"][0]
            self.assertAlmostEqual(session["energy_kwh"], 7.2, places=2)
            self.assertTrue(session["intervals"])
        run(scenario())

    def test_idle_ticks_do_not_rewrite_the_store(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            await runtime._svc_register(Call({"charger_id": "NX1", "charger": plan_data()["charger"]}))
            await runtime._evaluate("NX1")
            settled = self.hass.delayed_saves
            for minute in range(1, 6):
                Clock.now = T0 + timedelta(minutes=minute)
                await runtime._evaluate("NX1")
            self.assertEqual(self.hass.delayed_saves, settled)
        run(scenario())

    def test_active_plan_idle_ticks_do_not_rewrite_the_store(self):
        async def scenario():
            self.hass.set_charger("connected")
            # Put the cheap window 3 hours in the future so the plan sits in `scheduled`
            # waiting for its window; updated_at still advances each tick and must not save.
            self.hass.tibber_prices = [
                (T0 + timedelta(hours=h), 2.0 if h < 3 else 0.1)
                for h in range(12)
            ]
            runtime = await self.start()
            await runtime._svc_submit(Call(plan_data()))
            await runtime._evaluate("NX1")
            settled = self.hass.delayed_saves
            for minute in range(1, 6):
                Clock.now = T0 + timedelta(minutes=minute)
                await runtime._evaluate("NX1")
            self.assertEqual(self.hass.delayed_saves, settled)
        run(scenario())

    def test_far_future_deadline_is_rejected(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            bad = plan_data()
            bad["deadline"] = (T0 + timedelta(days=30)).isoformat()
            with self.assertRaises(runtime_module.ServiceValidationError):
                await runtime._svc_submit(Call(bad))
        run(scenario())

    def test_failed_stop_is_retried_after_restart_until_confirmed(self):
        async def scenario():
            self.hass.set_charger("charging", power=7.2)
            runtime = await self.start()
            await runtime._svc_submit(Call(plan_data(target=7.2)))
            Clock.now = T0 + timedelta(minutes=60)
            self.hass.set_charger("charging", power=7.2, energy=7.3)
            original = runtime_module.SERVICE_TIMEOUT
            try:
                runtime_module.SERVICE_TIMEOUT = 0.05
                self.hass.hang_switch = True
                await runtime._evaluate("NX1")
            finally:
                runtime_module.SERVICE_TIMEOUT = original
                self.hass.hang_switch = False
            self.assertIn("command_unconfirmed", runtime.plans["NX1"].warnings)
            Clock.now = T0 + timedelta(minutes=65)
            self.hass.set_charger("charging", power=7.2, energy=7.9)
            restarted = await self.start()
            await restarted._evaluate("NX1")
            self.assertEqual(self.hass.switch_commands(), ["turn_off", "turn_off"])
            Clock.now = T0 + timedelta(minutes=66)
            self.hass.set_charger("connected", energy=7.9)
            await restarted._evaluate("NX1")
            self.assertEqual(restarted.plans["NX1"].phase, "complete")
        run(scenario())

    def test_a_switch_call_that_never_answers_times_out_and_frees_the_charger(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            original = runtime_module.SERVICE_TIMEOUT
            runtime_module.SERVICE_TIMEOUT = 0.05
            try:
                self.hass.hang_switch = True
                await asyncio.wait_for(runtime._svc_submit(Call(plan_data())), timeout=5)
                self.hass.hang_switch = False
                await asyncio.wait_for(runtime._evaluate("NX1"), timeout=5)
            finally:
                runtime_module.SERVICE_TIMEOUT = original
        run(scenario())

    def test_stopping_drops_every_listener_and_writes_the_final_state(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            await runtime._svc_register(Call({"charger_id": "NX1", "charger": plan_data()["charger"]}))
            await runtime.async_stop()
            self.assertIn("tick", self.hass.unsubscribed)
            self.assertIn("state", self.hass.unsubscribed)
            self.assertIn("NX1", self.hass.persisted["chargers"])
        run(scenario())


class PriceScheduleRuntimeTests(unittest.TestCase):
    def setUp(self) -> None:
        Clock.now = T0
        self.hass = FakeHass()
        self.hass.config.time_zone = "UTC"

    async def start(self) -> runtime_module.Runtime:
        runtime = runtime_module.Runtime(self.hass)
        await runtime.async_start()
        return runtime

    def bands(self, currency: str = "SEK") -> dict[str, Any]:
        data = plan_data()
        data["price"] = {"source": "bands", "currency": currency,
                         "bands": [{"start": "22:00", "end": "06:00", "price": 0.4},
                                   {"start": "06:00", "end": "22:00", "price": 2.0}]}
        return data

    def test_bands_plan_the_cheap_night_and_survive_a_restart(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            response = await runtime._svc_submit(Call(self.bands()))
            self.assertEqual(response["attributes"]["price_source"], "fixed time bands")
            self.assertTrue(response["attributes"]["windows"][0]["start"].startswith("2026-11-16T22:00"))
            await runtime._svc_register(Call({"charger_id": "NX1", "charger": plan_data()["charger"]}))
            restarted = await self.start()
            self.assertEqual(restarted.chargers["NX1"]["price"]["source"], "bands")
            self.assertNotIn(("tibber", "get_prices"), [(d, s) for d, s, _ in self.hass.calls])
        run(scenario())

    def test_a_price_sensor_plans_from_its_timestamps(self):
        async def scenario():
            self.hass.set_charger("connected")
            self.hass.states_table["sensor.spot"] = FakeState("1", {
                "unit_of_measurement": "SEK/kWh",
                "raw_today": [{"start": (T0 + timedelta(hours=h)).isoformat(), "value": 0.1 if h >= 4 else 2.0}
                              for h in range(12)],
            }, T0)
            runtime = await self.start()
            data = plan_data()
            data["price"] = {"source": "sensor", "entity_id": "sensor.spot"}
            preview = await runtime._svc_preview(Call(data))
            self.assertEqual(preview["attributes"]["price_source"], "sensor.spot")
            self.assertTrue(preview["attributes"]["windows"][0]["start"].startswith("2026-11-16T22:00"))
            self.assertNotIn("NX1", runtime.chargers)
        run(scenario())

    def test_a_schedule_in_another_currency_is_refused_and_changes_nothing(self):
        async def scenario():
            self.hass.set_charger("connected")
            runtime = await self.start()
            for data in (self.bands("EUR"), {**plan_data(), "price": {"source": "sensor", "entity_id": "sensor.none"}}):
                with self.assertRaises(ServiceValidationError):
                    await runtime._svc_submit(Call(data))
            self.assertEqual(runtime.plans, {})
            self.assertEqual(runtime.chargers, {})
        run(scenario())


class SolarRuntimeTests(unittest.TestCase):
    def setUp(self) -> None:
        Clock.now = T0
        self.hass = FakeHass()
        self.hass.tibber_prices = cheap_now()
        self.hass.services.has_service = lambda domain, name: domain in ("tibber", "easee")

    def grid(self, watts: float) -> None:
        self.hass.states_table["sensor.grid"] = FakeState(str(watts / 1000), {"unit_of_measurement": "kW"}, Clock.now)

    def limits(self) -> list[int]:
        return [data["current"] for domain, _, data in self.hass.calls if domain == "easee"]

    async def start(self) -> runtime_module.Runtime:
        runtime = runtime_module.Runtime(self.hass)
        await runtime.async_start()
        return runtime

    async def paired(self) -> runtime_module.Runtime:
        self.hass.set_charger("connected")
        self.grid(-6000)
        runtime = await self.start()
        await runtime._svc_register(Call({"charger_id": "NX1", "charger": plan_data()["charger"]}))
        return runtime

    solar_data = {"charger_id": "NX1", "grid_power": "sensor.grid", "limiter": {"type": "easee", "target": "EH1"},
                  "start_after_s": 0}

    def test_follows_the_surplus_and_survives_a_restart(self):
        async def scenario():
            runtime = await self.paired()
            answer = await runtime._svc_start_solar(Call(self.solar_data))
            self.assertEqual(answer, {"state": "charging", "limit_a": 8})
            self.assertEqual(self.hass.calls[-1], ("easee", "set_charger_dynamic_limit", {"charger_id": "EH1", "current": 8}))
            self.assertEqual(self.hass.published["sensor.hisingen_home_charging_solar_nx1"][0], "charging")
            second = await self.start()
            Clock.now = T0 + timedelta(minutes=2)
            self.hass.set_charger("charging", power=5.5)
            self.grid(-2000)
            await second._evaluate("NX1")
            self.assertEqual(self.limits(), [8, 10])
        run(scenario())

    def test_status_names_the_controller_meter_age_and_last_request(self):
        async def scenario():
            runtime = await self.paired()
            await runtime._svc_start_solar(Call(self.solar_data))
            _, attributes = self.hass.published["sensor.hisingen_home_charging_solar_nx1"]
            self.assertEqual(attributes["controller"], "solar")
            self.assertEqual((attributes["limiter"], attributes["requested_a"], attributes["limit_a"]), ("easee", 8, 8))
            self.assertEqual(attributes["maximum_current"], 16)
            self.assertEqual(attributes["meter_reported_at"], T0.isoformat())
            # The meter goes quiet: its age keeps growing while the sensor keeps reporting.
            Clock.now = T0 + timedelta(minutes=20)
            await runtime._evaluate("NX1")
            _, attributes = self.hass.published["sensor.hisingen_home_charging_solar_nx1"]
            self.assertEqual(attributes["meter_reported_at"], T0.isoformat())
            self.assertEqual(attributes["updated_at"], Clock.now.isoformat())
            restarted = await self.start()
            self.assertEqual(restarted.solar["NX1"][1].requested_a, runtime.solar["NX1"][1].requested_a)
        run(scenario())

    def test_a_rehearsal_sends_nothing_and_names_the_retained_limit(self):
        async def scenario():
            runtime = await self.paired()
            await runtime._svc_start_solar(Call(self.solar_data))
            sent = len(self.hass.calls)
            before = runtime.solar["NX1"][1].to_dict()
            report = await runtime._svc_rehearse(Call({"charger_id": "NX1"}))
            by_failure = {row["failure"]: row for row in report["scenarios"]}
            self.assertEqual(by_failure["meter_loss"]["fallback"], "pauses")
            self.assertEqual(by_failure["meter_loss"]["limit_a"], 0)
            self.assertEqual(by_failure["meter_loss"]["after_s"], 300)
            self.assertEqual(by_failure["home_assistant_restart"]["limit_a"], 8)
            self.assertTrue(by_failure["charger_unavailable"]["limit_may_remain"])
            self.assertEqual(len(self.hass.calls), sent)
            self.assertEqual(runtime.solar["NX1"][1].to_dict(), before)
            await runtime._svc_submit(Call(plan_data()))
            report = await runtime._svc_rehearse(Call({"charger_id": "NX1"}))
            self.assertEqual(report["scenarios"][0]["fallback"], "plan_unaffected")
            self.assertFalse(report["scenarios"][1]["limit_may_remain"])
        run(scenario())

    def test_a_plan_from_the_mac_keeps_its_split_times(self):
        async def scenario():
            runtime = await self.paired()
            data = plan_data()
            deadline = datetime.fromisoformat(data["deadline"])
            windows = [
                {"start": (deadline - timedelta(hours=hours)).isoformat(),
                 "end": (deadline - timedelta(hours=hours - 1)).isoformat()}
                for hours in (5, 2)
            ]
            data.update(windows=windows, minimum_percent=30)
            report = await runtime._svc_submit(Call(data))
            attributes = report["attributes"]
            self.assertEqual([w["start"] for w in attributes["windows"]], [w["start"] for w in windows])
            self.assertEqual(attributes["minimum_percent"], 30)
            self.assertEqual(datetime.fromisoformat(attributes["deadline"]), deadline)
            plan = runtime.plans["NX1"]
            self.assertEqual(type(plan).from_dict(plan.to_dict()).fixed_windows, plan.fixed_windows)
            data.update(windows=list(reversed(windows)))
            with self.assertRaises(Exception):
                await runtime._svc_submit(Call(data))
        run(scenario())

    def test_a_plan_takes_the_charger_and_its_full_current(self):
        async def scenario():
            runtime = await self.paired()
            await runtime._svc_start_solar(Call(self.solar_data))
            Clock.now = T0 + timedelta(minutes=2)
            self.hass.set_charger("charging", power=5.5)
            self.grid(0)
            await runtime._svc_submit(Call(plan_data()))
            self.assertEqual(self.limits(), [8, 16])
            self.assertEqual(self.hass.published["sensor.hisingen_home_charging_solar_nx1"][0], "plan_running")
        run(scenario())

    def test_stopping_gives_the_limit_back_and_forgets_the_setup(self):
        async def scenario():
            runtime = await self.paired()
            await runtime._svc_start_solar(Call(self.solar_data))
            self.assertEqual(await runtime._svc_stop_solar(Call({"charger_id": "NX1"})), {"state": "off"})
            self.assertEqual(self.limits(), [8, 16])
            self.assertEqual(self.hass.persisted["solar"], {})
        run(scenario())

    def test_a_refused_command_is_tried_again_and_blocks_stopping(self):
        async def scenario():
            runtime = await self.paired()
            await runtime._svc_start_solar(Call(self.solar_data))

            async def refuse(*_: Any, **__: Any) -> None:
                raise RuntimeError("offline")

            self.hass.services.async_call = refuse
            with self.assertRaises(ServiceValidationError):
                await runtime._svc_stop_solar(Call({"charger_id": "NX1"}))
            self.assertIn("NX1", runtime.solar)
            self.assertEqual(runtime.solar["NX1"][1].limit_a, 8)
        run(scenario())

    def test_refuses_a_setup_it_cannot_run(self):
        async def scenario():
            runtime = await self.paired()
            for changes in ({"charger_id": "other"}, {"grid_power": "sensor.missing"}, {"phases": 2}):
                with self.assertRaises(ServiceValidationError):
                    await runtime._svc_start_solar(Call({**self.solar_data, **changes}))
            self.hass.services.has_service = lambda domain, name: False
            with self.assertRaises(ServiceValidationError):
                await runtime._svc_start_solar(Call(self.solar_data))
            self.assertEqual(runtime.solar, {})
        run(scenario())


if __name__ == "__main__":
    unittest.main()
