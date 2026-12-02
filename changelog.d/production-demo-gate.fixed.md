- **Release builds no longer expose or activate demo mode.** A development toggle cannot carry
  sample telemetry into an installed app: production builds ignore and remove the persisted demo
  flag, and the account settings switch is available only in debug builds.
