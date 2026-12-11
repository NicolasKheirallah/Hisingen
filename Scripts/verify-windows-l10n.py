#!/usr/bin/env python3
"""Ratchet user-visible literals in the Windows WinUI app.

Swift has two checks for its own sources (``check-localization.py`` for resource tables and
``audit-l10n-literals.mjs`` for keys used in code). Neither can see C# or XAML, where a literal
displayed in a TextBlock or passed as a fallback would otherwise ship in English in every
locale. This audit covers ``Windows/src/Hisingen.App`` only.

C# string arguments to the sanctioned lookup helpers are fallbacks for a real resource key, so
they are not findings. Calls to local ``(key, fallback)`` wrappers are detected from their
declarations in the same file, or in the other partial files of the same class, and masked too.
Everything else with two or more word characters and a space is a user-visible literal. XAML
uses ``x:Uid`` with an English fallback for the same purpose: ``Text``, ``Content`` and ``Header``
on an element with ``x:Uid`` are masked, as are markup extensions starting with ``{``.

Diagnostic event names, redaction templates, JSON payloads, date formats and other identifiers
are not copy either, so logging and telemetry sinks are masked by call name and their value
patterns join the allowlist. Existing findings are recorded in
Scripts/windows-l10n-literals-baseline.json. The baseline may only shrink: ``--update-baseline``
removes retired entries but refuses to accept new literals, so a new untranslated string must get
a resource key or an ``x:Uid`` instead of joining the waiver list. Creating a missing baseline is
the one time every current literal is recorded.

    python3 Scripts/verify-windows-l10n.py
    python3 Scripts/verify-windows-l10n.py --update-baseline
"""
from __future__ import annotations

import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP_DIR = ROOT / "Windows" / "src" / "Hisingen.App"
BASELINE_PATH = ROOT / "Scripts" / "windows-l10n-literals-baseline.json"

SKIP_DIRS = {"bin", "obj", ".git", ".vs", "generated", "generatedcode", "generatedfiles"}
GENERATED_FILE_RE = re.compile(r"(?:\.g\.i|\.g|\.designer|\.generated)\.cs$", re.IGNORECASE)

# Calls whose string arguments are resource keys, sanctioned English fallbacks or format
# arguments. ``Text`` and ``Loc`` are local helper names used across the app; a property
# assignment such as ``block.Text = ...`` is not a call and does not match.
SANCTIONED_CALLS = (
    "AppStrings.Get",
    "AppStrings.Find",
    "NowResources.Get",
    "NowResources.Format",
    "SettingsUi.Loc",
    "SettingsPage.Text",
    "StyleFor",
    "Localized",
    "Text",
    "Loc",
)

# Calls whose literal arguments select framework, persistence, or serialized-data members
# rather than display copy. These values are parsed as identifiers and never rendered directly.
NON_COPY_IDENTIFIER_CALLS = (
    "Bool",
    "Instant",
    "Number",
    "SetTargetProperty",
    "Storyboard.SetTargetProperty",
    "String",
    "TryGetProperty",
)

# A local wrapper is a method or constructor whose first parameter is a key/uid/id and whose
# second is the fallback text (or a label/title/format derived from it). App.CarData.cs Row and
# Take are the model: the first two string arguments name the resource and its English text.
WRAPPER_DECL_RE = re.compile(
    r"\b([A-Za-z_]\w*)\s*\(\s*string\s*\??\s*(?:key|uid|id)\b[^)\n]*,"
    r"\s*string\s*\??\s*(?:fallback\w*|label|title|format\w*|property|text|note|key)\b"
)

# A localizer passed as a delegate is the same key/fallback contract as a declared wrapper:
# ``Func<string, string, string> text`` receives a resource key and its English fallback.
LOCALIZER_DELEGATE_RE = re.compile(
    r"\bFunc\s*<\s*string\s*,\s*string\s*,\s*string\s*>\s+([A-Za-z_]\w*)"
)

# Local diagnostics wrappers and the logging/telemetry receivers they forward to take English
# event names, not copy. Property assignments and UI validation helpers such as SettingsUi.Error
# are deliberately not matched here: their arguments may be shown to the user.
# ReportFailure is a UI notice path, not a diagnostic sink: its messages are user copy.
LOCAL_LOG_CALL_RE = re.compile(r"\b(?:Log|Track|Emit|Record|Diagnose)\w*\s*\(")
DIAGNOSTIC_RECEIVER_RE = re.compile(
    r"\b(?:log|logger|diagnostics|fileLog|telemetry|StartupLog|Debug|Trace|Console)\s*\??\s*\.\s*"
    r"(?:Info|Warn|Error|Debug|Trace|Event|Track|Write|WriteLine)\s*\("
)

# Only attributes that display copy are audited. Geometry, font stacks and grid definitions
# contain spaces but are not strings a translator would see.
XAML_TEXT_ATTRS = frozenset({
    "Text", "Content", "Header", "Title", "PlaceholderText", "Description",
    "ToolTipService.ToolTip", "AutomationProperties.Name", "AutomationProperties.HelpText",
})
XAML_UID_ATTR = "{http://schemas.microsoft.com/winfx/2006/xaml}Uid"
XAML_UID_FALLBACKS = frozenset({
    "Text", "Content", "Header", "Title", "PlaceholderText", "Description",
    "ToolTipService.ToolTip", "AutomationProperties.Name", "AutomationProperties.HelpText",
})

# Proper nouns, units and separators that are identical in every locale. These are the Windows
# counterparts of the Swift checker's brand and unit words; a brand alone is never copy.
EXACT_ALLOWED = frozenset({
    "Hisingen", "Home Assistant", "Polestar", "Volvo", "Tibber", "Perific", "NexBlue",
    "Easee", "Zaptec", "Windows", "Windows Hello", "GitHub", "Microsoft", "Apple",
    "Elvia", "Liander", "German Netzentgelte", "Ellevio (effektavgift)", "ENTSO-E",
    "Vattenfall E4", "Vattenfall T4", "Radius Elnet", "Spot",
    "kWh", "MWh", "Wh", "kW", "MW", "W", "V", "A", "km", "km/h", "mi", "mph", "m/s",
    "min", "h", "s", "kg", "L", "l/100km", "kr", "kr/kWh", "/kWh", "öre", "øre", "dB", "Hz",
    "µg/m³", "%", "×", "·", "±", "\u00a0",
    # Locale and Windows identifiers that are shown as identifiers rather than translated copy.
    "Norsk bokmål", "Norsk nynorsk", "W. Europe Standard Time", "12HourClock", "24HourClock",
})

# Format-only values carry placeholders, numeric specifiers and punctuation, no words to
# translate. Registry keys, URIs and protocol identifiers are likewise not user copy.
FORMAT_ONLY_RE = re.compile(r"\{[^}]*\}|%[-\d.+ ]*[a-zA-Z@]|\d+|[^\w\s]|[\s_]")
GEOMETRY_RE = re.compile(r"[MmLlHhVvCcSsQqTtAaZz0-9.,\s-]+\Z")
REGISTRY_RE = re.compile(r"(?:HKEY_|HKCU\\|HKLM\\|Software\\)", re.IGNORECASE)
DIAGNOSTIC_TEXT_RE = re.compile(r"\bredacted\b|\bRedact\s*\(", re.IGNORECASE)
JSON_PAYLOAD_RE = re.compile(r"[\[{].*[\]}]", re.DOTALL)
DATE_FORMAT_RE = re.compile(r"[dMyHhmsft0:/.\- ]+\Z")
SNAKE_IDENTIFIER_RE = re.compile(r"[a-z][a-z0-9]*(?:_[a-z0-9]+)+\Z")
RESOURCE_KEY_RE = re.compile(
    r"(?:HisingenChart[A-Za-z0-9]+Brush|NowIcon[A-Za-z0-9]+)\Z"
)

# Values that select a preference, telemetry key, anchor, activation or wire state are
# identifiers, not copy. UI copy is a sentence or a capitalized label; these lone lowercase
# tokens are the app's persisted/enum values. The list is explicit so a new lowercase label
# cannot join it silently.
IDENTIFIER_VALUES = frozenset({
    "abort", "above", "active", "address", "afternoon", "augmented", "awards", "below",
    "brakes", "calculated", "car", "chargers", "charts", "clear", "climate", "compact",
    "completed", "custom", "denmark", "development", "ellevio", "elvia", "enabled",
    "entsoe", "evening", "export", "fail", "false", "filter", "fixture", "flat", "freshness",
    "germany", "grand", "hidden", "history", "hood", "large", "lat", "liander", "location",
    "log", "lon", "maintenance", "measured", "mid", "monthly", "morning", "netherlands",
    "nickname", "norway", "now", "observations", "open", "overview", "plan", "range",
    "registration", "relaxed", "report", "retail", "retained", "routines", "sessions",
    "settings", "signin", "soc", "specs", "spot", "stale", "start", "state", "stop",
    "subheadline", "summary", "sunroof", "target", "telemetry", "temperature", "test",
    "trigger", "trip", "true", "wallbox", "warranty", "weather", "weekdays", "wide",
    "window", "front left", "front right", "rear left", "rear right",
    # CarPage equipment-label matching fragments: FigureFromCard/FigureFromEquipment
    # Contains() checks against provider row labels/titles; the matched provider
    # value is rendered, never the fragment. Log section ids are HistoryGroup.Contains
    # arguments in LogCompositionPlan.SummaryCardInGroup. "dumps" is the crash-dump
    # directory segment and "launch" a startup-continuation key argument; none render.
    "color", "colour", "paint", "power", "drive", "drive type", "drivetrain",
    "consumption", "efficiency", "emissions", "month",
    "dumps", "launch",
})

# Non-copy fragments and magic values that are still part of a composed key, file name, host
# or protocol. Kept explicit so a new sentence cannot hide behind a prefix.
NON_COPY_FRAGMENTS = frozenset({
    "_account", "direct_charger_", "planner-autostart|{scope.Provider}|{scope.AccountId}|"
    "{scope.Vin}|", "price ", "info-", "manual-", "-render", "hisingen-",
    "hero-{Guid.NewGuid():N}{ExtensionOf(uri)}", "api.open-meteo.com",
    "web-api.tp.entsoe.eu", "conve:lock", "conve:unlock", "conve:honk_flash",
    "SQLite format 3", "True", "Deferred", "Downloaded", "Scheduled",
    "Poor", "Good", "Strong", "Unknown", "Open", "Ajar", "Door",
    "(0x{hresult:X8})", "Tibber (", "Driving", "Other", "Failed", "Aborted",
    "Active", "Cable connected", "Cable disconnected", "Availability", "Notifications",
    # StartupLog fallback line (ThemeService): file-log/Debug/Console only, never UI.
    "StartupLog: diagnostic formatting failed",
    # App.HistoryReader ReadCore sentence: its only reach is the StartupLog.Write(
    # "history-read", exception) catch in Read; the user-visible text is the separate
    # Localized failureText. Diagnostic only, like the ThemeService line above.
    "History store is unavailable.",
    # Scanner artifacts of the interpolated ShellLinkContinuationKey string: the
    # interpolation-hole code and its trailing fragment, captured as if they were
    # string content. Exact matches only; fragments of a FormattableString.Invariant
    # continuation key, never rendered.
    "{timer.StartHour}:{timer.StopHour}:{timer.Active}:{(timer.Weekdays is null ? string.Empty : string.Join(",
    ", timer.Weekdays))}",
})
UPPER_IDENTIFIER_RE = re.compile(r"[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*_?\Z")
KEBAB_IDENTIFIER_RE = re.compile(r"[a-z][a-z0-9]*(?:-[a-z0-9]+)+\Z")
CAMEL_IDENTIFIER_RE = re.compile(r"[a-z][a-z0-9]*(?:[A-Z][a-z0-9]*)+\Z")
PASCAL_IDENTIFIER_RE = re.compile(r"[A-Z][a-z0-9]+(?:[A-Z][a-z0-9]*)+\Z")
DOTTED_IDENTIFIER_RE = re.compile(r"[A-Za-z][A-Za-z0-9]*(?:\.[A-Za-z0-9]+)+\Z")
FILE_NAME_RE = re.compile(
    r"[\w.-]+\.(?:sqlite3|db|json|plist|xml|txt|log|png|jpe?g|gif|webp|bmp|pdf|xlsx|tsv|csv|gpx|lock)\Z",
    re.IGNORECASE,
)
FILE_EXTENSION_RE = re.compile(r"(?:\.[A-Za-z0-9]+)+\Z")
# A single-token filename glob (for example a directory sweep pattern) selects files and
# is never rendered; a sentence cannot match because spaces are not in the class. A trailing
# extension after the * is allowed, still as one token with a single wildcard.
GLOB_PATTERN_RE = re.compile(r"[A-Za-z0-9_.\-]+\*[A-Za-z0-9_.\-]*\Z")
# Pure continuation-key fragments ("jump:", "protocol:", "shell:{link.Action}:..."):
# one token of identifier characters and {}:,- separators, with no spaces -- a sentence
# cannot match because spaces are excluded -- and at least one ':' or '{', the
# key-construction separators, so hyphenated words, GUIDs and locales do not match and
# a bare single word stays an explicit IDENTIFIER_VALUES entry instead.
KEY_FRAGMENT_RE = re.compile(r"(?=.*[:{])[A-Za-z0-9_.{}\:,\-]+\Z")
# Filename template: once {...} placeholders are removed the remainder must be a single
# filename-like token (no spaces), so a prose format with placeholders cannot match.
FILENAME_TEMPLATE_RE = re.compile(r"[A-Za-z0-9_.\-]+\.[A-Za-z0-9]+\Z")
NUMBER_UNIT_RE = re.compile(
    r"\d+(?:[.,]\d+)?\s*(?:min|h|s|km|mi|m|kg|kW|kWh|A|V|%|\u00b0C|\u00b0F|kPa|psi|bar|L)\Z"
)
SQL_STATEMENT_RE = re.compile(
    r"^\s*(?:SELECT\b.+?\bFROM|INSERT\s+INTO|UPDATE\s+\w+\s+SET|DELETE\s+FROM|"
    r"PRAGMA\s+\w+|CREATE\s+(?:TABLE|INDEX|VIEW)|ALTER\s+TABLE)\b",
    re.IGNORECASE | re.DOTALL,
)

# A format string may contain only placeholders, numbers, punctuation and unit tokens.
UNIT_TOKENS = frozenset({
    "kW", "kWh", "MWh", "Wh", "W", "V", "A", "km", "km/h", "mi", "mph", "m", "m/s",
    "min", "h", "s", "kg", "L", "l", "100km", "kWh/100km", "kWh/100mi", "mi/kWh",
    "kPa", "psi", "bar", "%", "\u00b0C", "\u00b0F", "CO", "CO\u2082", "g", "dB",
})


def unit_format_only(text: str) -> bool:
    stripped = re.sub(r"\{[^}]*\}", " ", text)
    tokens = re.findall(r"[A-Za-z\u00b0\u2082/%]+", stripped)
    return bool(tokens) and all(token in UNIT_TOKENS for token in tokens)

WORD_RE = re.compile(r"\w")
STRING_ESCAPE_RE = re.compile(r"\\(?:[\"\\'nrt0abfv]|u[0-9A-Fa-f]{4})")


def unescape(text: str) -> str:
    """Decode the escapes that affect whether a literal reads as user-visible copy."""
    def replace(match: re.Match[str]) -> str:
        token = match.group(0)[1:]
        if token.startswith("u"):
            return chr(int(token[1:], 16))
        return {
            "n": "\n", "r": "\r", "t": "\t", "0": "\0", "a": "\a", "b": "\b",
            "f": "\f", "v": "\v", '"': '"', "\\": "\\", "'": "'",
        }[token]

    return STRING_ESCAPE_RE.sub(replace, text)


def exempt(value: str) -> bool:
    text = value.strip()
    if (
        not text
        or text in EXACT_ALLOWED
        or text.casefold() in {v.casefold() for v in EXACT_ALLOWED}
        or text in NON_COPY_FRAGMENTS
        or value in NON_COPY_FRAGMENTS
    ):
        return True
    if not FORMAT_ONLY_RE.sub("", text):
        return True
    if GEOMETRY_RE.fullmatch(text) and not re.search(r"[A-Za-z]{2,}", text):
        return True
    if REGISTRY_RE.search(text) or "://" in text or text.startswith(("ms-", "pack:", "\\\\")):
        return True
    if DIAGNOSTIC_TEXT_RE.search(text):
        return True
    if '"' in text and JSON_PAYLOAD_RE.fullmatch(text):
        return True
    if DATE_FORMAT_RE.fullmatch(text):
        return True
    if SNAKE_IDENTIFIER_RE.fullmatch(text):
        return True
    if (
        text in IDENTIFIER_VALUES
        or UPPER_IDENTIFIER_RE.fullmatch(text)
        or KEBAB_IDENTIFIER_RE.fullmatch(text)
        or CAMEL_IDENTIFIER_RE.fullmatch(text)
        or PASCAL_IDENTIFIER_RE.fullmatch(text)
        or DOTTED_IDENTIFIER_RE.fullmatch(text)
        or FILE_NAME_RE.fullmatch(text)
        or FILE_EXTENSION_RE.fullmatch(text)
        or GLOB_PATTERN_RE.fullmatch(text)
        or KEY_FRAGMENT_RE.fullmatch(text)
        or NUMBER_UNIT_RE.fullmatch(text)
    ):
        return True
    if "{" in text and FILENAME_TEMPLATE_RE.fullmatch(re.sub(r"\{[^}]*\}", "", text)):
        return True
    if SQL_STATEMENT_RE.search(text):
        return True
    if unit_format_only(text):
        return True
    if RESOURCE_KEY_RE.fullmatch(text):
        return True
    return False


def candidate(value: str) -> bool:
    """Any word-like user copy, including single words such as Cancel or Unavailable."""
    return bool(re.search(r"[A-Za-z]{2,}", value)) and not exempt(value)


def walk_sources():
    for path in sorted(APP_DIR.rglob("*")):
        if not path.is_file() or path.suffix not in {".cs", ".xaml"}:
            continue
        if any(part.lower() in SKIP_DIRS for part in path.relative_to(APP_DIR).parts[:-1]):
            continue
        if GENERATED_FILE_RE.search(path.name):
            continue
        yield path


def blank(chars: list[str], start: int, end: int) -> None:
    for index in range(start, end):
        if chars[index] != "\n":
            chars[index] = " "


def scan_csharp(text: str):
    """Return (decoded literal, line number, start offset) triples outside comments."""
    chars = list(text)
    literals = []
    index = 0
    length = len(text)

    def record(start: int, end: int, raw: str) -> None:
        if raw.startswith("@\""):
            value = raw[2:-1].replace('""', '"')
        elif raw.startswith('"""'):
            value = raw[3:-3]
        else:
            value = unescape(raw[1:-1])
        literals.append((value, text.count("\n", 0, start) + 1, start, end))
        blank(chars, start, end)

    while index < length:
        char = text[index]
        if text.startswith("//", index):
            end = text.find("\n", index)
            end = length if end < 0 else end
            blank(chars, index, end)
            index = end
            continue
        if text.startswith("/*", index):
            end = text.find("*/", index + 2)
            end = length if end < 0 else end + 2
            blank(chars, index, end)
            index = end
            continue
        if char == "@" and text.startswith('@"', index):
            end = index + 2
            while end < length:
                if text[end] == '"':
                    if end + 1 < length and text[end + 1] == '"':
                        end += 2
                        continue
                    end += 1
                    break
                end += 1
            record(index, end, text[index:end])
            index = end
            continue
        if text.startswith('"""', index):
            end = text.find('"""', index + 3)
            end = length if end < 0 else end + 3
            record(index, end, text[index:end])
            index = end
            continue
        if char == '"':
            end = index + 1
            while end < length:
                if text[end] == "\\":
                    end += 2
                    continue
                if text[end] == '"':
                    end += 1
                    break
                end += 1
            record(index, end, text[index:end])
            index = end
            continue
        if char == "'":  # a char literal can hold quotes and comment markers
            end = index + 1
            while end < length:
                if text[end] == "\\":
                    end += 2
                    continue
                if text[end] == "'":
                    end += 1
                    break
                end += 1
            blank(chars, index, end)
            index = end
            continue
        index += 1

    return literals, "".join(chars)


def paren_spans(syntax: str, pattern: re.Pattern[str]):
    """Byte ranges of calls matched by ``pattern``, including nested parentheses."""
    spans = []
    for match in pattern.finditer(syntax):
        opening = syntax.rfind("(", match.start(), match.end())
        depth = 0
        for index in range(opening, len(syntax)):
            if syntax[index] == "(":
                depth += 1
            elif syntax[index] == ")":
                depth -= 1
                if depth == 0:
                    spans.append((opening, index))
                    break
    return sorted(spans)


def call_spans(syntax: str, names: set[str]):
    """Byte ranges of sanctioned calls, including nested parentheses."""
    alternatives = "|".join(sorted((re.escape(name) for name in names), key=len, reverse=True))
    return paren_spans(syntax, re.compile(r"\b(?:" + alternatives + r")\s*\("))


def partial_group(path: Path) -> list[Path]:
    """The files that declare one partial class: same folder, same name before the first dot.

    ``App.Accounts.cs`` and ``App.xaml.cs`` are both ``App``. A wrapper declared in one partial
    file masks its calls in the others, as it does at compile time.
    """
    stem = path.name.split(".")[0]
    return [other for other in path.parent.glob(stem + ".*cs") if other.name.split(".")[0] == stem]


def wrapper_names(path: Path) -> set[str]:
    names: set[str] = set()
    for member in partial_group(path):
        _, syntax = scan_csharp(member.read_text(encoding="utf-8", errors="replace"))
        names.update(WRAPPER_DECL_RE.findall(syntax))
        names.update(LOCALIZER_DELEGATE_RE.findall(syntax))
    return names


def audit_csharp(path: Path, findings: dict[str, list[str]]) -> None:
    text = path.read_text(encoding="utf-8", errors="replace")
    literals, syntax = scan_csharp(text)
    names = set(SANCTIONED_CALLS)
    names.update(wrapper_names(path))
    spans = call_spans(syntax, names)
    spans.extend(paren_spans(syntax, LOCAL_LOG_CALL_RE))
    spans.extend(paren_spans(syntax, DIAGNOSTIC_RECEIVER_RE))
    spans.extend(paren_spans(syntax, re.compile(r"\b(?:DllImport|LibraryImport)\s*\(")))
    spans.extend(call_spans(syntax, set(NON_COPY_IDENTIFIER_CALLS)))
    relative = path.relative_to(ROOT).as_posix()
    for value, line, start, end in literals:
        if not candidate(value):
            continue
        # A case label or switch-expression arm is a matched value, never displayed copy.
        prefix = syntax[max(0, start - 8):start]
        suffix = syntax[end:end + 4].lstrip()
        if re.search(r"\bcase\s*$", prefix) or suffix.startswith("=>"):
            continue
        if any(opening <= start <= closing for opening, closing in spans):
            continue
        findings.setdefault(value, []).append(f"{relative}:{line}")


def xaml_line(text: str, attribute: str, value: str) -> int:
    needle = re.compile(re.escape(attribute) + r'="([^"]*)"')
    for match in needle.finditer(text):
        if match.group(1) == value:
            return text.count("\n", 0, match.start()) + 1
    return text.count("\n") + 1


def audit_xaml(path: Path, findings: dict[str, list[str]]) -> None:
    text = path.read_text(encoding="utf-8", errors="replace")
    root = ET.fromstring(text)
    relative = path.relative_to(ROOT).as_posix()
    for element in root.iter():
        has_uid = XAML_UID_ATTR in element.attrib
        for attribute, value in element.attrib.items():
            if attribute not in XAML_TEXT_ATTRS:
                continue
            if value.strip().startswith("{"):
                continue
            if has_uid and attribute in XAML_UID_FALLBACKS:
                continue
            if not candidate(value):
                continue
            findings.setdefault(value, []).append(f"{relative}:{xaml_line(text, attribute, value)}")


def discover():
    findings: dict[str, list[str]] = {}
    for path in walk_sources():
        if path.suffix == ".cs":
            audit_csharp(path, findings)
        else:
            audit_xaml(path, findings)
    return findings


def read_baseline() -> set[str]:
    try:
        data = json.loads(BASELINE_PATH.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return set()
    return set(data) if isinstance(data, list) else set()


def write_baseline(values) -> None:
    ordered = sorted(values)
    BASELINE_PATH.write_text(json.dumps(ordered, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"WINDOWS_L10N_BASELINE_UPDATED: {len(ordered)} literal(s)")


def main(argv: list[str]) -> int:
    findings = discover()
    baseline = read_baseline()
    if argv == ["--update-baseline"]:
        added = sorted(set(findings) - baseline)
        if BASELINE_PATH.exists() and added:
            print(f"WINDOWS_L10N_BASELINE_FAILED: {len(added)} new literal(s) cannot join the baseline:", file=sys.stderr)
            for value in added:
                print(f'  "{value}"  at {", ".join(findings[value][:3])}', file=sys.stderr)
            print("Give each string a resource key or x:Uid instead.", file=sys.stderr)
            return 1
        write_baseline(findings)
        return 0

    new = sorted(set(findings) - baseline)
    if new:
        print(f"WINDOWS_L10N_FAILED: {len(new)} new user-visible literal(s):", file=sys.stderr)
        for value in new:
            print(f'  "{value}"  at {", ".join(findings[value][:3])}', file=sys.stderr)
        return 1
    retired = sorted(baseline - set(findings))
    print(
        "WINDOWS_L10N_PASSED: all literals keyed or baselined "
        f"({len(findings)} discovered, {len(baseline & set(findings))} baselined, {len(retired)} ready to retire)"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
