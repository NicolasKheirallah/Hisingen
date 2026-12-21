"""Solar charging: when it starts, follows, holds, pauses and lets go."""
from __future__ import annotations

import unittest

from .helpers import at
from custom_components.hisingen_home_charging import solar


def setup(**changes) -> solar.SolarSetup:
    return solar.SolarSetup(**{"limiter": "easee", "limiter_target": "EH1", "grid_power": "sensor.grid", **changes})


class House:
    """A charger that obeys, behind a meter that adds up."""

    def __init__(self, config: solar.SolarSetup, status: str = "connected") -> None:
        self.config, self.state, self.status = config, solar.SolarState(), status
        self.limit = 0
        self.sent: list[solar.Action] = []

    def tick(self, minute: float, spare_w: float | None) -> str:
        charger_w = self.limit * self.config.watts_per_amp if self.status == "charging" else 0.0
        grid = None if spare_w is None else charger_w - spare_w
        action = solar.step(self.config, self.state, solar.Reading(self.status, charger_w, grid), at(minute))
        if action:
            solar.attempted(self.state, at(minute))
            solar.applied(self.state, action)
            self.sent.append(action)
            if action.limit_a is not None:
                self.limit = action.limit_a
            if self.config.limiter == "easee":
                self.status = "charging" if self.limit else "connected"
            elif action.switch:
                self.status = "charging" if action.switch == "turn_on" else "finished"
        return self.state.status

    def limits(self) -> list[int | None]:
        return [action.limit_a for action in self.sent]


class SolarTests(unittest.TestCase):
    def test_starts_after_a_steady_surplus_and_follows_it(self):
        house = House(setup())
        self.assertEqual(house.tick(0, 6000), solar.STATUS_STARTING)
        self.assertEqual(house.tick(1, 6000), solar.STATUS_STARTING)
        self.assertEqual(house.tick(2, 6000), solar.STATUS_CHARGING)
        self.assertEqual(house.tick(3, 8000), solar.STATUS_CHARGING)
        house.tick(4, 60_000)
        house.tick(5, 60_000)
        self.assertEqual(house.limits(), [8, 11, 16])

    def test_a_passing_cloud_holds_the_minimum_and_a_long_one_pauses(self):
        house = House(setup())
        for minute in range(3):
            house.tick(minute, 6000)
        self.assertEqual(house.tick(3, 1000), solar.STATUS_HOLDING)
        self.assertEqual(house.tick(5, 6000), solar.STATUS_CHARGING)
        for minute in range(6, 12):
            house.tick(minute, 1000)
        self.assertEqual(house.limits(), [8, 6, 8, 6, 0])
        self.assertEqual(house.tick(12, 1000), solar.STATUS_NO_SURPLUS)

    def test_a_gap_in_the_surplus_restarts_the_wait(self):
        house = House(setup())
        house.tick(0, 6000)
        house.tick(1, 0)
        house.tick(2, 6000)
        house.tick(3, 6000)
        self.assertEqual(house.sent, [])

    def test_a_silent_meter_counts_as_no_surplus(self):
        house = House(setup())
        for minute in range(3):
            house.tick(minute, 6000)
        for minute in range(3, 9):
            self.assertEqual(house.tick(minute, None), solar.STATUS_NO_READING if minute < 8 else solar.STATUS_NO_SURPLUS)
        self.assertEqual(house.limits(), [8, 6, 0])

    def test_never_sends_twice_within_a_minute(self):
        house = House(setup(start_after_s=0))
        house.tick(0, 6000)
        house.tick(0.5, 9000)
        self.assertEqual(house.limits(), [8])
        house.tick(1, 9000)
        self.assertEqual(house.limits(), [8, 12])

    def test_one_phase_needs_a_third_of_the_power(self):
        house = House(setup(phases=1, start_after_s=0))
        house.tick(0, 1500)
        self.assertEqual(house.limits(), [6])

    def test_the_reserve_is_left_for_the_house(self):
        house = House(setup(start_after_s=0, reserve_w=500))
        house.tick(0, 4600)
        self.assertEqual(house.sent, [])
        house.tick(1, 4700)
        self.assertEqual(house.limits(), [6])

    def test_a_full_or_missing_car_is_left_alone(self):
        for status, expected in (("completed", solar.STATUS_CAR_DONE), ("disconnected", solar.STATUS_NO_CAR),
                                 ("idle", solar.STATUS_NO_CAR), ("error", solar.STATUS_UNAVAILABLE),
                                 ("unavailable", solar.STATUS_UNAVAILABLE)):
            house = House(setup(start_after_s=0), status)
            self.assertEqual(house.tick(0, 9000), expected)
            self.assertEqual(house.sent, [])

    def test_a_charger_paused_here_starts_again_even_if_it_calls_itself_finished(self):
        for limiter in ("easee", "number"):
            house = House(setup(limiter=limiter, start_after_s=0, stop_after_s=0))
            house.tick(0, 6000)
            house.tick(1, 0)
            house.status = "finished"
            house.tick(2, 6000)
            self.assertEqual(house.limits()[-1], 8, limiter)
            self.assertEqual(house.status, "charging")

    def test_a_number_limit_pauses_and_starts_with_the_switch(self):
        house = House(setup(limiter="number", limiter_target="number.limit", start_after_s=0, stop_after_s=0))
        house.tick(0, 6000)
        house.tick(1, 0)
        self.assertEqual([action.switch for action in house.sent], ["turn_on", "turn_off"])

    def test_a_charge_already_running_is_brought_down_to_the_surplus(self):
        house = House(setup(), "charging")
        house.limit = 16
        house.tick(0, 5000)
        self.assertEqual(house.limits(), [7])

    def test_a_charger_with_no_power_reading_is_not_guessed_at(self):
        state = solar.SolarState()
        self.assertIsNone(solar.step(setup(), state, solar.Reading("connected", 0.0, None), at(0)))
        action = solar.step(setup(), state, solar.Reading("charging", None, -9000.0), at(1))
        self.assertEqual(state.status, solar.STATUS_NO_READING)
        self.assertEqual(action, solar.Action(6))

    def test_release_returns_the_normal_limit_once(self):
        state = solar.SolarState(limit_a=0)
        self.assertEqual(solar.release(setup(), state), solar.Action(16))
        solar.applied(state, solar.Action(16))
        self.assertIsNone(solar.release(setup(), state))
        self.assertIsNone(solar.release(setup(), solar.SolarState()))

    def test_setup_round_trips_and_refuses_nonsense(self):
        config = setup(phases=1, grid_export="sensor.export")
        self.assertEqual(solar.SolarSetup.from_dict({**config.to_dict(), "later_field": 1}), config)
        self.assertIsNone(config.problem())
        for changes in ({"phases": 2}, {"minimum_current": 5}, {"minimum_current": 20}, {"maximum_current": 63},
                        {"limiter": "other"}, {"limiter_target": ""}, {"voltage": 400}, {"reserve_w": -1}):
            self.assertIsNotNone(setup(**changes).problem(), changes)


if __name__ == "__main__":
    unittest.main()
