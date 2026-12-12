"""Sync the Windows shell resources and icon from the repository assets."""

import argparse
import json
from pathlib import Path
import re
import struct
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
APP = ROOT / "Windows/src/Hisingen.App"
STRINGS = ROOT / "Sources/Hisingen/Resources"
TABLES = Path(__file__).resolve().parent / "shell-strings"


def load_table(name):
    return json.loads((TABLES / f"{name}.json").read_text(encoding="utf-8"))


OPEN_MAIN_WINDOW = load_table("open_main_window")
SETTINGS_STRINGS = load_table("settings_strings")
VIEW_STRINGS = load_table("view_strings")
NEW_VIEW_STRINGS = load_table("new_view_strings")
RUNTIME_STRINGS = load_table("runtime_strings")
REDESIGN_STRINGS = load_table("redesign_strings")
SETTING_LABEL_SOURCES = load_table("setting_label_sources")
SECTION_LABEL_SOURCES = load_table("section_label_sources")
TAB_LABEL_SOURCES = load_table("tab_label_sources")
SETTINGS_AGENT_STRINGS = load_table("settings_agent_strings")
SHELL_AGENT_STRINGS = load_table("shell_agent_strings")
TRAY_MENU_STRINGS = load_table("tray_menu_strings")
COMPACT_FLYOUT_STRINGS = load_table("compact_flyout_strings")
SHELL_PAGE_STRINGS = load_table("shell_page_strings")
NOW_PAGE_STRINGS = load_table("now_page_strings")
PLAN_PAGE_STRINGS = load_table("plan_page_strings")
LOG_PAGE_STRINGS = load_table("log_page_strings")
CAR_PAGE_STRINGS = load_table("car_page_strings")
SETTINGS_PAGE_STRINGS = load_table("settings_page_strings")
ONBOARDING_AUTOMATION_STRINGS = load_table("onboarding_automation_strings")
PARITY_STRINGS = load_table("parity_strings")
CARD_NAME_SOURCES = load_table("card_name_sources")


def build_catalog_sources():
    sources = {"TrayTooltip": "Hisingen"}
    for stable_id, source in SETTING_LABEL_SOURCES.items():
        sources[f"Settings.{stable_id}.Label"] = source
        sources[f"Settings.{stable_id}.AutomationProperties.Name"] = source
    for section, source in SECTION_LABEL_SOURCES.items():
        sources[f"Settings.Section.{section}"] = source
        sources[f"Settings.Section.{section}Name"] = source
    for token, source in TAB_LABEL_SOURCES.items():
        sources[f"Tab.{token}.Header"] = source
        sources[f"Tab.{token}.AutomationProperties.Name"] = source
    for raw_id, source in CARD_NAME_SOURCES.items():
        sources[f"Card.{raw_id}.AccessibleName"] = source
        sources[f"Card.{raw_id}.HighContrast"] = source
        sources[f"Card.{raw_id}.AutomationProperties.Name"] = source
    return sources


CATALOG_SOURCES = build_catalog_sources()
TRANSLATION_STATS = {}


def source_string(source, key):
    pattern = rf'^"{re.escape(key)}"\s*=\s*("(?:[^"\\]|\\.)*");'
    matches = re.findall(pattern, source, re.MULTILINE)
    if len(matches) != 1:
        raise ValueError(f"Expected one translation of {key!r}, found {len(matches)}")
    return json.loads(matches[0])


FIXED_TOKENS = ("{", "%", "×", "\n")


def has_fixed_tokens(value):
    return any(token in value for token in FIXED_TOKENS)


# A few shared English words have a different sense in this app than the macOS string of the
# same spelling. "Cleared" here means a warning was resolved, not clear weather.
TRANSLATION_OVERRIDES = {
    "sv": {"Cleared": "Åtgärdad"},
    "da": {"Cleared": "Afhjulpet"},
    "nb": {"Cleared": "Løst"},
    "nn": {"Cleared": "Løyst"},
    "de": {"Cleared": "Behoben"},
    "fr": {"Cleared": "Résolu"},
    "es": {"Cleared": "Resuelto"},
    "it": {"Cleared": "Risolto"},
    "pl": {"Cleared": "Wyczyszczone"},
    "pt": {"Cleared": "Resolvido"},
    "fi": {"Cleared": "Poistunut"},
    "ko": {"Cleared": "해제됨"},
    "nl": {"Cleared": "Opgelost"},
    "zh-Hans": {"Cleared": "已解除"},
}


# Carrying a macOS translation over to a Windows string that differs only in form: placeholder
# syntax, end punctuation, "&" against "and", hyphens, litre spelling and letter case. Anything
# that changes a word is listed by hand in mac_aliases.json. Nothing is machine translated.
MAC_PLACEHOLDER_RE = re.compile(
    r"%(?:(\d+)\$)?[-+ 0#]*\d*(?:\.\d+)?(?:lld|llu|ld|lu|d|i|u|f|s|@)|%%")
WINDOWS_PLACEHOLDER_RE = re.compile(r"\{\d+(?:[,:][^{}]*)?\}")
STRINGS_ENTRY_RE = re.compile(r'^("(?:[^"\\]|\\.)*")\s*=\s*("(?:[^"\\]|\\.)*");', re.MULTILINE)
TRAILING_PUNCTUATION_RE = re.compile(r"(?:\.\.\.|[.:?!\u2026\u3002\uff1a\uff1f\uff01])$")
CJK_PUNCTUATION = {".": "\u3002", ":": "\uff1a", "?": "\uff1f", "!": "\uff01"}
_PARSED = {}


def strings_table(source):
    table = _PARSED.get(source)
    if table is None:
        table = {}
        for key, value in STRINGS_ENTRY_RE.findall(source):
            try:
                table[json.loads(key)] = json.loads(value)
            except json.JSONDecodeError:
                continue
        _PARSED[source] = table
    return table


def trailing_punctuation(value):
    match = TRAILING_PUNCTUATION_RE.search(value)
    return match.group(0) if match else ""


def normal_form(value):
    value = MAC_PLACEHOLDER_RE.sub(lambda m: "%" if m.group(0) == "%%" else "\x01", value)
    value = WINDOWS_PLACEHOLDER_RE.sub("\x01", value)
    for old, new in (("\u2019", "'"), ("\u2018", "'"), ("\u201c", '"'), ("\u201d", '"'),
                     (" & ", " and "), ("litre", "liter"), ("-", " ")):
        value = value.replace(old, new)
    value = " ".join(value.split())
    return value[:len(value) - len(trailing_punctuation(value))].casefold()


def mac_index():
    global _MAC_INDEX
    if _MAC_INDEX is None:
        english = strings_table((STRINGS / "en.lproj/Localizable.strings").read_text(encoding="utf-8-sig"))
        _MAC_INDEX = {}
        for key in english:
            _MAC_INDEX.setdefault(normal_form(key), []).append(key)
    return _MAC_INDEX


_MAC_INDEX = None
MAC_ALIASES = load_table("mac_aliases")


def mac_candidates(fallback):
    alias = MAC_ALIASES.get(fallback)
    if alias is not None:
        return [alias]
    wanted = trailing_punctuation(fallback)
    # Closest first: the same letter case, then the same end punctuation.
    return sorted(
        mac_index().get(normal_form(fallback), []),
        key=lambda key: (
            key != fallback,
            key[:1].isupper() != fallback[:1].isupper(),
            trailing_punctuation(key) != wanted,
            sum(word[:1].isupper() for word in key.split()) != sum(word[:1].isupper() for word in fallback.split()),
            key))


def convert_placeholders(mac_key, translation, fallback):
    """Rewrite %@ and %d as the Windows fallback's {n}. None when they cannot be paired."""
    wanted = WINDOWS_PLACEHOLDER_RE.findall(fallback)
    source = [m for m in MAC_PLACEHOLDER_RE.finditer(mac_key) if m.group(0) != "%%"]
    if not source:
        return None if wanted else translation
    if len(source) != len(wanted):
        return None
    position = 0

    def replace(match):
        nonlocal position
        if match.group(0) == "%%":
            return "%"
        if match.group(1):
            index = int(match.group(1)) - 1
        else:
            index = position
            position += 1
        if not 0 <= index < len(wanted):
            raise IndexError(match.group(0))
        return wanted[index]

    try:
        converted = MAC_PLACEHOLDER_RE.sub(replace, translation)
    except IndexError:
        return None
    return converted if sorted(WINDOWS_PLACEHOLDER_RE.findall(converted)) == sorted(wanted) else None


def match_form(locale, mac_key, translation, fallback):
    """Give a carried translation the end punctuation and first-letter case of the fallback."""
    wanted, had = trailing_punctuation(fallback), trailing_punctuation(mac_key)
    if wanted != had:
        translation = translation[:len(translation) - len(trailing_punctuation(translation))].rstrip()
        if locale == "zh-Hans":
            wanted = CJK_PUNCTUATION.get(wanted, wanted)
        translation += wanted
    first, rest = translation[:1], translation[1:]
    if fallback[:1].isupper() and first.islower() and not rest[:1].isupper():
        return first.upper() + rest
    # German nouns keep their capital; an acronym keeps its second one.
    if locale != "de" and fallback[:1].islower() and first.isupper() and not rest[:1].isupper():
        return first.lower() + rest
    return translation


UNIT_SUFFIX_RE = re.compile(r"^(.*) (\((?:kWh|kW|km|A)\))$")


def carried_translation(locale, table, fallback):
    unit = UNIT_SUFFIX_RE.match(fallback)
    if unit and not mac_candidates(fallback):
        base = carried_translation(locale, table, unit.group(1))
        return None if base is None else f"{base} {unit.group(2)}"
    for key in mac_candidates(fallback):
        if key not in table:
            continue
        converted = convert_placeholders(key, table[key], fallback)
        if converted is None:
            continue
        # A brand or unit the macOS table leaves alone stays in the fallback's own form.
        return fallback if table[key] == key else match_form(locale, key, converted, fallback)
    return None


def localized_value(locale, source, fallback):
    override = TRANSLATION_OVERRIDES.get(locale, {}).get(fallback)
    if override is not None:
        return override
    stats = TRANSLATION_STATS.setdefault(locale, {"translated": 0, "english": 0, "fallback": []})
    if locale == "en-US":
        stats["english"] += 1
        return fallback
    value = carried_translation(locale, strings_table(source), fallback)
    if value is None:
        stats["fallback"].append(fallback)
        return fallback
    stats["translated" if value != fallback else "english"] += 1
    return value


def resource_names(content):
    return [element.get("name") for element in ET.fromstring(content).findall("data")]


PSEUDO_PREFIX = "⟦"
PSEUDO_SUFFIX = "⟧"
PSEUDO_LOWER = "áḃćďéƒĝĥíĵḱĺḿńóṕqřśţúṽẃxýź"
PSEUDO_UPPER = "ÁḂĆĎÉƑĜĤÍĴḰĹḾŃÓṔQŔŚŢÚṼẂXÝŹ"
PSEUDO_ACCENTS = str.maketrans(
    "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ", PSEUDO_LOWER + PSEUDO_UPPER)
PSEUDO_UNITS = ("kWh", "kW", "kr/kWh", "kr", "/kWh", "km", "°C", "°F")
PSEUDO_UNIT_RE = re.compile(
    r"(?<!\w)(?:" + "|".join(re.escape(unit) for unit in sorted(PSEUDO_UNITS, key=len, reverse=True))
    + r")(?!\w)", re.IGNORECASE)
PSEUDO_URL_RE = re.compile(r"(?:https?://|mailto:|www\.)\S+", re.IGNORECASE)
PLACEHOLDER_RE = re.compile(r"\{[^{}]*\}")


def is_pseudo_exempt(value):
    return has_fixed_tokens(value) or bool(PSEUDO_UNIT_RE.search(value)) or bool(PSEUDO_URL_RE.search(value))


def pseudo_value(value):
    if is_pseudo_exempt(value):
        return value
    return PSEUDO_PREFIX + value.translate(PSEUDO_ACCENTS) + PSEUDO_SUFFIX


def protected_tokens(value):
    return (
        tuple(PLACEHOLDER_RE.findall(value)),
        tuple(PSEUDO_URL_RE.findall(value)),
        tuple(match.group(0) for match in PSEUDO_UNIT_RE.finditer(value)),
        value.count("%@"),
        value.count("%"),
        value.count("×"),
        value.count("\n"),
    )


def pseudo_content(content):
    root = ET.fromstring(content)
    for data in root.findall("data"):
        value = data.find("value")
        if value is not None and value.text is not None:
            value.text = pseudo_value(value.text)
    ET.indent(root, space="  ")
    return ET.tostring(root, encoding="utf-8", xml_declaration=True) + b"\n"


def validate_pseudo(real_content, generated_content, label):
    real_root = ET.fromstring(real_content)
    generated_root = ET.fromstring(generated_content)
    real_data = real_root.findall("data")
    generated_data = generated_root.findall("data")
    real_headers = [(header.get("name"), header.find("value").text) for header in real_root.findall("resheader")]
    generated_headers = [
        (header.get("name"), header.find("value").text) for header in generated_root.findall("resheader")
    ]
    if (real_root.tag != generated_root.tag or len(real_root) != len(generated_root)
            or real_headers != generated_headers or len(real_data) != len(generated_data)):
        raise ValueError(f"{label}: pseudo resource structure differs")
    for data, generated in zip(real_data, generated_data):
        name = data.get("name")
        if data.attrib != generated.attrib or name != generated.get("name"):
            raise ValueError(f"{label}: pseudo resource name or attributes differ for {name}")
        value = data.find("value").text or ""
        transformed = generated.find("value").text or ""
        if protected_tokens(value) != protected_tokens(transformed):
            raise ValueError(f"{label}: pseudo placeholder counts differ for {name}")
        if is_pseudo_exempt(value):
            if transformed != value:
                raise ValueError(f"{label}: pseudo changed a fixed token for {name}")
            continue
        if not (transformed.startswith(PSEUDO_PREFIX) and transformed.endswith(PSEUDO_SUFFIX)):
            raise ValueError(f"{label}: pseudo marker missing for {name}")
        core = transformed[len(PSEUDO_PREFIX):-len(PSEUDO_SUFFIX)]
        if core != value.translate(PSEUDO_ACCENTS):
            raise ValueError(f"{label}: pseudo changed a non-accent character for {name}")


def pseudo_outputs(out_dir):
    for path, content in outputs():
        if path.suffix != ".resw":
            continue
        generated = pseudo_content(content)
        validate_pseudo(content, generated, path.parent.name)
        yield out_dir / path.relative_to(APP), generated


def resources(locale, source):
    root = ET.Element("root")
    for name, value in (
        ("resmimetype", "text/microsoft-resx"),
        ("version", "2.0"),
    ):
        ET.SubElement(ET.SubElement(root, "resheader", name=name), "value").text = value

    for name, value in (
        ("NoVehicleSelected.Text", source_string(source, "No vehicle selected")),
        ("OpenMainWindow", OPEN_MAIN_WINDOW[locale]),
        ("QuitHisingen", source_string(source, "Quit Hisingen")),
        ("TrayTooltipFallback", "Hisingen"),
        *((name, localized_value(locale, source, value)) for name, value in SETTINGS_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in VIEW_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in NEW_VIEW_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in RUNTIME_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in REDESIGN_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in SETTINGS_AGENT_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in ONBOARDING_AUTOMATION_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in PARITY_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in SHELL_AGENT_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in TRAY_MENU_STRINGS.items()),
        *((name, localized_value(locale, source, value)) for name, value in COMPACT_FLYOUT_STRINGS.items()),
        *((name, localized_value(locale, source, value))
          for table in (SHELL_PAGE_STRINGS, NOW_PAGE_STRINGS, PLAN_PAGE_STRINGS, LOG_PAGE_STRINGS,
                        CAR_PAGE_STRINGS, SETTINGS_PAGE_STRINGS)
          for name, value in table.items()),
        *((name, localized_value(locale, source, key)) for name, key in CATALOG_SOURCES.items()),
    ):
        data = ET.SubElement(root, "data", {"name": name, "xml:space": "preserve"})
        ET.SubElement(data, "value").text = value

    ET.indent(root, space="  ")
    return ET.tostring(root, encoding="utf-8", xml_declaration=True) + b"\n"


def icon_bytes():
    icon = (ROOT / "Resources/Hisingen.icns").read_bytes()
    frames = {}
    offset = 8
    while offset < len(icon):
        kind, size = struct.unpack_from(">4sI", icon, offset)
        if kind in (b"ic11", b"ic12", b"ic07", b"ic08"):
            frames[kind] = icon[offset + 8:offset + size]
        offset += size

    frame_types = (b"ic11", b"ic12", b"ic07", b"ic08")
    ico = bytearray(struct.pack("<3H", 0, 1, len(frame_types)))
    offset = 6 + 16 * len(frame_types)
    for kind in frame_types:
        frame = frames[kind]
        width, height = struct.unpack_from(">2I", frame, 16)
        ico += struct.pack("<4B2H2I", width % 256, height % 256, 0, 0, 1, 32, len(frame), offset)
        offset += len(frame)
    for kind in frame_types:
        ico += frames[kind]
    return bytes(ico)


def outputs():
    locales = {path.stem for path in STRINGS.glob("*.lproj")}
    if locales != OPEN_MAIN_WINDOW.keys():
        raise ValueError(f"Shell translations differ from source locales: {locales ^ OPEN_MAIN_WINDOW.keys()}")
    for locale in sorted(locales):
        source = (STRINGS / f"{locale}.lproj/Localizable.strings").read_text(encoding="utf-8-sig")
        qualifier = {"en": "en-US", "zh": "zh-Hans"}.get(locale, locale)
        yield APP / "Strings" / qualifier / "Resources.resw", resources(locale, source)
    yield APP / "Assets/Hisingen.ico", icon_bytes()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--report", action="store_true", help="show carried-over translations per locale")
    parser.add_argument("--pseudo", action="store_true", help="write pseudo-localized resources to --pseudo-out")
    parser.add_argument("--pseudo-out", type=Path, help="scratch directory for pseudo-localized resources")
    args = parser.parse_args()

    if args.pseudo:
        if args.pseudo_out is None:
            parser.error("--pseudo requires --pseudo-out DIR")
        if args.check or args.report:
            parser.error("--pseudo cannot be combined with --check or --report")
        destination = args.pseudo_out.resolve()
        app = APP.resolve()
        if destination == app or app in destination.parents:
            parser.error("--pseudo-out must be outside Windows/src/Hisingen.App")
        for path, content in pseudo_outputs(destination):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
        return
    if args.pseudo_out is not None:
        parser.error("--pseudo-out requires --pseudo")

    generated = list(outputs())

    baseline = None
    problems = []
    for path, content in generated:
        if path.suffix != ".resw":
            continue
        names = resource_names(content)
        keys = set(names)
        if len(names) != len(keys):
            problems.append(f"{path.parent.name}: duplicate resource names")
        # PRI rejects a name that is both a resource and a scope of another name.
        collisions = set()
        for name in names:
            parts = name.split(".")
            for index in range(1, len(parts)):
                parent = ".".join(parts[:index])
                if parent in keys:
                    collisions.add(parent)
        if collisions:
            problems.append(f"{path.parent.name}: resources also used as scopes: {', '.join(sorted(collisions))}")
        if baseline is None:
            baseline = set(names)
        elif set(names) != baseline:
            problems.append(f"{path.parent.name}: resource key set differs from the first locale")
    if problems:
        parser.exit(1, "Invalid Windows shell resources:\n" + "\n".join(problems) + "\n")

    stale = []
    for path, content in generated:
        if path.is_file() and path.read_bytes().replace(b"\r\n", b"\n") == content and path.suffix == ".resw":
            continue
        if path.is_file() and path.read_bytes() == content:
            continue
        if args.check:
            stale.append(str(path.relative_to(ROOT)))
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
    if stale:
        parser.exit(1, "Stale Windows shell resources:\n" + "\n".join(stale) + "\n")

    if args.report:
        print(f"resource keys per locale: {len(baseline)}")
        print(f"catalog keys: {len(CATALOG_SOURCES)}")
        for locale in sorted(TRANSLATION_STATS):
            stats = TRANSLATION_STATS[locale]
            print(
                f"{locale}: {stats['translated']} carried-over translations, "
                f"{stats['english']} English source values, {len(stats['fallback'])} English fallbacks")


if __name__ == "__main__":
    main()
