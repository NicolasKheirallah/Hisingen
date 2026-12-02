# Design adaptation

[DESIGN.md](../../DESIGN.md) is authoritative. Use spec figures above labels, square internal geometry, hairlines and a 2 DIP underline for selected tabs. Match the hierarchy and information density described by the design contract, then verify the result in the live Windows app. The images under `assets/screenshots/` are macOS references, not Windows visual baselines.

**Windows chrome decision (30 November 2026):** Hisingen content goes inside Windows chrome. The system owns window corners, shadows, backdrop, menus, dialogs, focus visuals and notifications; Hisingen owns typography, figures, hairlines, the car and live colour inside them. This matches how DESIGN.md treats AppKit on macOS. The flyout and floating panel therefore keep square internal geometry and a hairline boundary, and use system materials only where they do not introduce gradients or rounded Hisingen surfaces.

Use Segoe UI Variable for the Windows build and confirm its measurements and numeral legibility in the native app. Use the Windows outline icon system and preserve accessible names. Keep normal, selected, live, stale, unknown and warning states distinguishable without color. Resolve high contrast through system resources. Motion is meaningful during refresh, selection and pending or active operations and must follow reduced-motion preferences.

Ordinary desktop widths keep native 1:1 page measurements; scaling starts only on very wide canvases. Responsive column thresholds grow with the system text scale so accessibility sizing changes layout before it compresses labels or controls.

Windows charts use one native contract: labelled axes and units, a concise series legend, theme-aware series colours, stable dash/marker differences that survive colour loss, explicit text/table alternatives, and a pointer plus Left/Right/Home/End scrub path. Missing intervals stay open when the model carries a maximum gap; positive-only bar and meter charts begin at zero. Session charts separate different units onto labelled scales rather than normalising unrelated values onto one axis.

| Role | Light | Dark |
| --- | --- | --- |
| Monochrome canvas | `#FFFFFF` | `#000000` |
| Primary ink | `#000000` | `#FFFFFF` |
| Studio fill | `#EFEFEF` | `#1A1A1A` |
| Live fill | `#B5770F` | `#E8A93A` |

Match all shipped themes and their persisted IDs from `Palette.swift`: Hisingen, Monochrome Precision, Heritage Blue, Nordic Night, Aurora Borealis, Charcoal Gold, Circuit Blue, Gothenburg Forest and Sand Dune. The source `Palette+Custom.swift` resolves reader colors, including a 4.7:1 target across foreground and surface pairings. Preserve brand defaults, car overrides and appearance separately. Reuse authored vehicle art paths after asset and appearance review.

Preserve the Now instrument, time-first Plan, evidence-first Log and specification-led Car. The localized Settings index stays searchable. Preserve all 15 source locales, the separate clock override and locale-sensitive formatting. Keep WinUI keyboard access, UI Automation names and focus cues in every view.

Antislop gate: **UNVERIFIED**. The five required files at `~/.agents/skills/antislop*/SKILL.md` were absent on this host. The repository design was read and remains directly applicable. Review actual windows, DPI, focus and all view states before assigning visual compliance.
