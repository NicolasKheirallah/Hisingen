"""Price sensors and fixed time bands, including gaps, negative prices, currencies and clock changes."""
from __future__ import annotations

import unittest
from datetime import datetime, timedelta, timezone
from zoneinfo import ZoneInfo

from tests.helpers import planner

from custom_components.hisingen_home_charging import schedules

STOCKHOLM = ZoneInfo("Europe/Stockholm")


def utc(*parts: int) -> datetime:
    return datetime(*parts, tzinfo=timezone.utc)


def day_night(night: float = 0.5, day: float = 2.0) -> list[schedules.Band]:
    return schedules.parse_bands(
        [{"start": "22:00", "end": "06:00", "price": night}, {"start": "06:00", "end": "22:00", "price": day}]
    )


class BandTests(unittest.TestCase):
    def test_spring_clock_change_prices_a_twenty_three_hour_day(self):
        start, end = utc(2027, 3, 27, 23), utc(2027, 3, 28, 22)  # local midnight to local midnight
        slots = schedules.band_slots(day_night(), STOCKHOLM, start, end)
        self.assertEqual(sum(slot.seconds for slot in slots), 23 * 3600)
        night = sum(slot.seconds for slot in slots if slot.price == 0.5)
        self.assertEqual(night, 7 * 3600)

    def test_autumn_clock_change_prices_the_repeated_hour_twice(self):
        start, end = utc(2027, 10, 30, 22), utc(2027, 10, 31, 23)
        slots = schedules.band_slots(day_night(), STOCKHOLM, start, end)
        self.assertEqual(sum(slot.seconds for slot in slots), 25 * 3600)
        self.assertEqual(sum(slot.seconds for slot in slots if slot.price == 0.5), 9 * 3600)
        self.assertEqual(len({slot.start for slot in slots}), len(slots))

    def test_a_time_outside_every_band_is_left_out(self):
        bands = schedules.parse_bands([{"start": "22:00", "end": "00:00", "price": 1}])
        slots = schedules.band_slots(bands, timezone.utc, utc(2027, 1, 1), utc(2027, 1, 2))
        self.assertEqual(sum(slot.seconds for slot in slots), 2 * 3600)

    def test_negative_prices_are_kept_and_chosen_first(self):
        slots = schedules.band_slots(day_night(night=-0.4), timezone.utc, utc(2027, 1, 1, 20), utc(2027, 1, 2, 8))
        plan = planner.plan_windows(slots, utc(2027, 1, 1, 20), utc(2027, 1, 2, 8), 14.0, 7.0)
        self.assertTrue(plan.feasible)
        self.assertEqual(plan.windows[0].start, utc(2027, 1, 1, 22))
        self.assertLess(plan.cost, 0)

    def test_bad_bands_are_refused(self):
        for raw in (
            [],
            [{"start": "22:10", "end": "06:00", "price": 1}],
            [{"start": "22:00", "end": "06:00"}],
            [{"start": "22:00", "end": "06:00", "price": float("nan")}],
            [{"start": "00:00", "end": "12:00", "price": 1}, {"start": "11:45", "end": "13:00", "price": 2}],
        ):
            with self.assertRaises(schedules.ScheduleProblem):
                schedules.parse_bands(raw)


class SensorTests(unittest.TestCase):
    def attributes(self, entries: list[dict], unit: str = "SEK/kWh", **more) -> dict:
        return {"unit_of_measurement": unit, "raw_today": entries, **more}

    def hourly(self, hours: list[int], price: float = 1.0) -> list[dict]:
        return [{"start": f"2027-01-01T{hour:02d}:00:00+00:00", "value": price} for hour in hours]

    def test_reads_timestamped_entries_and_converts_the_unit(self):
        slots = schedules.sensor_slots(self.attributes(self.hourly([0, 1], 150.0), "öre/kWh"), "SEK")
        self.assertEqual([slot.price for slot in slots], [1.5, 1.5])
        self.assertEqual(slots[0].seconds, 3600)
        per_mwh = schedules.sensor_slots(
            {"unit_of_measurement": "EUR/MWh", "prices": [{"time": "2027-01-01T00:00:00Z", "price": -20}]}, "EUR"
        )
        self.assertEqual(per_mwh[0].price, -0.02)

    def test_accepts_datetime_objects_and_cents_flags(self):
        entry = {"start": utc(2027, 1, 1), "end": utc(2027, 1, 1, 0, 15), "value": 80}
        slots = schedules.sensor_slots(
            self.attributes([entry], "c/kWh", currency="EUR", price_in_cents=True), "EUR"
        )
        self.assertEqual(slots[0].price, 0.8)
        self.assertEqual(slots[0].seconds, 900)

    def test_a_missing_interval_stays_missing_and_is_estimated_by_the_planner(self):
        slots = schedules.sensor_slots(self.attributes(self.hourly([0, 1, 2, 5, 6], 1.0)), "SEK")
        self.assertEqual(sum(slot.seconds for slot in slots), 5 * 3600)
        filled = planner.fill_missing(slots, utc(2027, 1, 1, 8))
        estimated = [slot for slot in filled if slot.estimated]
        self.assertEqual(sum(slot.seconds for slot in estimated), 3 * 3600)
        self.assertEqual(sum(slot.seconds for slot in filled), 8 * 3600)

    def test_a_currency_that_differs_from_home_assistant_is_refused(self):
        for unit, attribute, home in (("EUR/kWh", None, "SEK"), ("øre/kWh", None, "SEK"), ("öre/kWh", "NOK", "SEK")):
            with self.assertRaisesRegex(schedules.ScheduleProblem, "Home Assistant is set to"):
                schedules.sensor_slots(self.attributes(self.hourly([0]), unit, currency=attribute), home)

    def test_units_and_lists_hisingen_cannot_read_are_refused(self):
        for attributes in (
            self.attributes(self.hourly([0]), "SEK"),
            self.attributes(self.hourly([0]), "pts/kWh"),
            {"unit_of_measurement": "SEK/kWh", "today": [1.0, 2.0]},
            self.attributes([{"start": "2027-10-31T02:00:00", "value": 1}]),  # no offset: ambiguous
        ):
            with self.assertRaises(schedules.ScheduleProblem):
                schedules.sensor_slots(attributes, "SEK")

    def test_offsets_keep_both_autumn_hours_apart(self):
        entries = [
            {"start": "2027-10-31T02:00:00+02:00", "value": 1},
            {"start": "2027-10-31T02:00:00+01:00", "value": 2},
            {"start": "2027-10-31T03:00:00+01:00", "value": 3},
        ]
        slots = schedules.sensor_slots(self.attributes(entries), "SEK")
        self.assertEqual([slot.price for slot in slots], [1, 2, 3])
        self.assertEqual(slots[1].start - slots[0].start, timedelta(hours=1))


if __name__ == "__main__":
    unittest.main()
