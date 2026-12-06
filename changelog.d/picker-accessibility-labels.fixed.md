- **Eight pop-up menus were announced without a name by VoiceOver.** The engine runtime, software
  install delay, history report period, location trigger event, recurring report cadence, calendar
  lead time, panel size and content density pickers hid their label and gave no accessibility
  label. Each now has one, and `Scripts/verify-ui-discipline.mjs` gains a `pickers` gate that
  fails on any new empty-title `Picker`.
