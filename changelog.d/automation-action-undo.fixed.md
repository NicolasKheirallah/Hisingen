- **Undo and Reset could leave an automation's action behind.** Rule actions such as Notify me
  or a Shortcut were stored outside the settings catalog, so undoing a rule action or resetting
  Automations did not remove it. Removing a rule now drops its action in the same change, and
  undo restores both.
