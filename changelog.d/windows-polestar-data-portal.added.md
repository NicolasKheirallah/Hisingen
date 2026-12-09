- **Polestar Developer Portal mode now connects instead of being refused.** Onboarding verifies
  the stored client ID and secret against the entered VIN, records the account for the next launch,
  and tells the reader to restart once. The portal mints its own M2M bearer and exposes telemetry
  only; remote controls stay hidden because the portal is read-only.
