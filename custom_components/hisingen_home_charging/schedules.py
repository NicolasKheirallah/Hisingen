"""Price schedules other than Tibber: a timestamped price sensor, or fixed time bands.

Pure Python. Both turn into the same ``planner.PriceSlot`` list the planner already reads, in the
currency Home Assistant is set to. An interval nobody priced is left out here, so the planner can
mark it as an estimate instead of treating a neighbouring price as if it were published.
"""
from __future__ import annotations

import math
import re
from collections import Counter
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone, tzinfo
from typing import Any

from . import planner

SOURCE_TIBBER = "tibber"
SOURCE_SENSOR = "sensor"
SOURCE_BANDS = "bands"
SOURCES = (SOURCE_TIBBER, SOURCE_SENSOR, SOURCE_BANDS)

QUARTER = timedelta(minutes=15)

# Attribute lists that carry a timestamp on every entry. A bare list of numbers is not read,
# because nothing says which hour each number belongs to.
_LISTS = ("raw_today", "raw_tomorrow", "prices_today", "prices_tomorrow", "prices", "data")
_START_KEYS = ("start", "start_time", "hour", "time")
_END_KEYS = ("end", "end_time")
_PRICE_KEYS = ("value", "price", "total")

# Each written unit with the currencies it can mean and its size in whole currency units.
_UNITS: dict[str, tuple[frozenset[str], float]] = {
    "öre": (frozenset({"SEK"}), 0.01),
    "ore": (frozenset({"SEK", "NOK", "DKK"}), 0.01),
    "øre": (frozenset({"NOK", "DKK"}), 0.01),
    "cent": (frozenset({"EUR", "USD", "AUD", "NZD", "CAD"}), 0.01),
    "c": (frozenset({"EUR", "USD", "AUD", "NZD", "CAD"}), 0.01),
    "ct": (frozenset({"EUR"}), 0.01),
    "¢": (frozenset({"USD", "EUR", "AUD", "NZD", "CAD"}), 0.01),
    "p": (frozenset({"GBP"}), 0.01),
    "rp": (frozenset({"CHF"}), 0.01),
    "gr": (frozenset({"PLN"}), 0.01),
    "kr": (frozenset({"SEK", "NOK", "DKK", "ISK"}), 1.0),
    "€": (frozenset({"EUR"}), 1.0),
    "$": (frozenset({"USD", "AUD", "NZD", "CAD"}), 1.0),
    "£": (frozenset({"GBP"}), 1.0),
    "zł": (frozenset({"PLN"}), 1.0),
}
_PER_ENERGY = {"kwh": 1.0, "mwh": 0.001, "wh": 1000.0}


class ScheduleProblem(ValueError):
    """Why a price source cannot be used, in words the reader can act on."""


@dataclass(frozen=True)
class Band:
    start_minute: int
    end_minute: int  # equal to the start means the whole day
    price: float

    def covers(self, minute: int) -> bool:
        if self.start_minute == self.end_minute:
            return True
        if self.start_minute < self.end_minute:
            return self.start_minute <= minute < self.end_minute
        return minute >= self.start_minute or minute < self.end_minute


def _minute(text: Any) -> int:
    match = re.fullmatch(r"(\d{1,2}):(\d{2})", str(text).strip())
    if match:
        hour, minute = int(match.group(1)), int(match.group(2))
        if hour == 24 and minute == 0:
            return 0
        if hour < 24 and minute in (0, 15, 30, 45):
            return hour * 60 + minute
    raise ScheduleProblem(f"'{text}' is not a time on a quarter hour, such as 06:00 or 22:15.")


def parse_bands(raw: Any) -> list[Band]:
    if not isinstance(raw, list) or not raw:
        raise ScheduleProblem("Add at least one time band.")
    bands: list[Band] = []
    for entry in raw:
        try:
            price = float(entry["price"])
            start, end = _minute(entry["start"]), _minute(entry["end"])
        except ScheduleProblem:
            raise
        except (KeyError, TypeError, ValueError) as error:
            raise ScheduleProblem("Each time band needs a start, an end and a price.") from error
        if not math.isfinite(price):
            raise ScheduleProblem("A time band price is not a number.")
        bands.append(Band(start, end, price))
    for minute in range(0, 24 * 60, 15):
        if sum(band.covers(minute) for band in bands) > 1:
            raise ScheduleProblem(f"Two time bands overlap at {minute // 60:02d}:{minute % 60:02d}.")
    return bands


def band_slots(bands: list[Band], zone: tzinfo, start: datetime, end: datetime) -> list[planner.PriceSlot]:
    """Quarter-hour slots between `start` and `end`, priced by the home's wall clock.

    Stepping in real time and asking the wall clock at each step is what gets both clock changes
    right: the hour skipped in spring never appears, and the repeated autumn hour is priced twice.
    """
    utc_start = start.astimezone(timezone.utc)
    cursor = utc_start.replace(minute=utc_start.minute - utc_start.minute % 15, second=0, microsecond=0)
    slots: list[planner.PriceSlot] = []
    while cursor < end:
        local = cursor.astimezone(zone)
        minute = local.hour * 60 + local.minute
        band = next((band for band in bands if band.covers(minute)), None)
        if band is not None:
            slots.append(planner.PriceSlot(cursor, cursor + QUARTER, band.price))
        cursor += QUARTER
    return slots


def unit_factor(unit: Any, attribute_currency: Any, home_currency: str | None, in_cents: bool = False) -> float:
    """What one unit of the sensor's price is worth in the home currency per kWh.

    Refuses a currency that differs from Home Assistant's: no exchange rate is invented.
    """
    text = str(unit or "").strip()
    head, slash, energy = text.partition("/")
    per = _PER_ENERGY.get(energy.strip().lower()) if slash else None
    if per is None:
        raise ScheduleProblem(f"The price sensor's unit '{text}' is not a price per kWh or MWh.")
    words = head.split()
    token = words[-1] if words else ""
    scale = 1.0
    currencies: frozenset[str] = frozenset()
    if re.fullmatch(r"[A-Z]{3}", token):
        currencies = frozenset({token})
    elif token.lower() in _UNITS:
        currencies, scale = _UNITS[token.lower()]
    else:
        raise ScheduleProblem(f"The price sensor's unit '{text}' names no currency Hisingen knows.")
    named = str(attribute_currency or "").strip().upper()
    if re.fullmatch(r"[A-Z]{3}", named):
        currencies = frozenset({named})
        if in_cents:
            scale = 0.01
    home = (home_currency or "").upper()
    if home and home not in currencies:
        raise ScheduleProblem(
            f"The price sensor is in {'/'.join(sorted(currencies))} but Home Assistant is set to {home}."
        )
    return scale * per


def _moment(value: Any) -> datetime | None:
    if isinstance(value, str):
        try:
            value = datetime.fromisoformat(value.replace("Z", "+00:00"))
        except ValueError:
            return None
    # A time without an offset is ambiguous for an hour every autumn, so it is not used.
    if not isinstance(value, datetime) or value.utcoffset() is None:
        return None
    return value.astimezone(timezone.utc)


def _first(entry: dict[str, Any], keys: tuple[str, ...]) -> Any:
    return next((entry[key] for key in keys if entry.get(key) is not None), None)


def sensor_slots(attributes: dict[str, Any], home_currency: str | None) -> list[planner.PriceSlot]:
    """The timestamped prices in a sensor's attributes, as slots in the home currency per kWh."""
    factor = unit_factor(
        attributes.get("unit_of_measurement"), attributes.get("currency"), home_currency,
        bool(attributes.get("price_in_cents")),
    )
    points: dict[datetime, tuple[datetime | None, float]] = {}
    for name in _LISTS:
        entries = attributes.get(name)
        if not isinstance(entries, list):
            continue
        for entry in entries:
            if not isinstance(entry, dict):
                continue
            start = _moment(_first(entry, _START_KEYS))
            try:
                price = float(_first(entry, _PRICE_KEYS))
            except (TypeError, ValueError):
                continue
            if start is None or not math.isfinite(price):
                continue
            points[start] = (_moment(_first(entry, _END_KEYS)), price * factor)
    if not points:
        raise ScheduleProblem("The price sensor has no timestamped prices in its attributes.")
    ordered = sorted(points)
    gaps = Counter(later - earlier for earlier, later in zip(ordered, ordered[1:]))
    # The usual spacing is the slot length. A longer gap is a missing interval, not a long slot.
    usual = max(gaps, key=lambda gap: (gaps[gap], -gap.total_seconds())) if gaps else timedelta(hours=1)
    usual = min(usual, timedelta(hours=1))
    slots: list[planner.PriceSlot] = []
    for index, start in enumerate(ordered):
        end, price = points[start]
        if end is None or end <= start:
            end = start + usual
        if index + 1 < len(ordered):
            end = min(end, ordered[index + 1])
        slots.append(planner.PriceSlot(start, end, price))
    return slots
