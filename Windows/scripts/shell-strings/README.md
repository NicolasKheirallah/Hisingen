# Shell string data files

`sync-shell-resources.py` loads each table with `load_table(name)`. Files are UTF-8 JSON objects
written with `ensure_ascii=False`, and object order is the order in which resources are emitted.
`python scripts/sync-shell-resources.py --check` from `Windows/` verifies that the generated
`.resw` files still match the committed ones (with CRLF/LF tolerance) and that `Assets/Hisingen.ico`
matches exactly.

`--pseudo --pseudo-out DIR` writes pseudo-localized resources from the same tables into `DIR`
only; it never writes to `Windows/src/Hisingen.App/Strings`. Values containing `{`, `%`, `×` or a
newline are exempt from the transform so placeholders and formatting stay intact.

The comments below moved here with the tables.

## open_main_window.json

One translated menu label per macOS locale.

## settings_strings.json

Shell strings introduced by the native Settings page. English fallbacks are used until
native-language review supplies per-locale wording (tracked in FEATURE-PARITY.md).

## view_strings.json

Resource keys used by the native views. Values are English fallbacks until each locale is
reviewed; no per-locale translation is invented here.

Within the table: Windows Hello confirmation names the command and a masked vehicle, never the
full VIN.

## new_view_strings.json

Keys used by the post-sign-in setup pass and by Now/Plan runtime lookups. English fallbacks keep
the generated set complete until each locale is reviewed.

## runtime_strings.json

Runtime lookups the shell performs through `ResourceLoader.GetString` and the local
`Localized`/`Text` helpers. These have no XAML uid, so the view generator above never emits them.
Prefix entries keep the literal audit keys resolvable; the concrete keys after each prefix cover
the values code appends at runtime (enum names, surface tokens and catalog ids).

Within the table:

- Share sheet and its consent wording (LogPage.xaml.cs, ShareService.cs).
- Planner consent rows shown in Settings → Automation.
- Tray tooltip keys from Hisingen.Domain/TrayStatus.cs.
- Visible text for NowPage TextBlocks that only had automation names.
- Literal keys used by MainWindow and PlanPage code-behind.
- Concrete keys appended at runtime by PlanPage.
- Keys resolved through the CarPage and SettingsPage Text helpers.
- Tray menu verbs and the Now control availability help resolved by code-behind.

## redesign_strings.json

Strings introduced by the native WinUI redesign of the shell and views. English fallbacks are used
until native-language review supplies per-locale wording, as with the tables above. The table is
grouped by owner: Shell, Now, Plan, Log, Car, Settings, Welcome, Sign-in.

## setting_label_sources.json, section_label_sources.json, tab_label_sources.json, card_name_sources.json

Keys in the catalog tables name the English source string in Localizable.strings. Resource names
keep the domain's stable ids, so a saved selection is not tied to a wording change.

## settings_agent_strings.json

Keys the Settings and onboarding page agents added after the catalog tables were generated. The
fallback is the English text in the view; a matching macOS source string replaces it when one is
available.

Diagnostics destination and editable global shortcuts. Placeholders stay in the English fallback
so every locale carries the same key set until native wording is reviewed.

## shell_agent_strings.json

Short agent-added runtime strings for Now, Plan, Log, commands and onboarding.

## tray_menu_strings.json

Tray right-click menu and tooltip. Prefer the exact English of a macOS Localizable.strings entry so
its translations carry over.

## compact_flyout_strings.json

Compact tray flyout. Prefer the exact English of a macOS Localizable.strings entry so its
translations carry over.

## shell_page_strings.json, now_page_strings.json, plan_page_strings.json, log_page_strings.json, car_page_strings.json, settings_page_strings.json

Page redesign, one table per owner so parallel edits never share lines. Prefer the exact English of
a macOS Localizable.strings entry so its translations carry over.

## onboarding_automation_strings.json

Automation names and help text added by the onboarding and automation views.

## mac_aliases.json

The sync script carries a macOS translation over when the English matches, ignoring placeholder
syntax (`%@`, `%d` become `{0}`), end punctuation, letter case, hyphens, "&" against "and", and a
trailing unit such as "(kWh)". This file maps the few other Windows strings that differ only in a
word form to their macOS key. Add an entry only when the meaning is the same; nothing is machine
translated. Strings without a match stay English. `--report` counts them per locale.
