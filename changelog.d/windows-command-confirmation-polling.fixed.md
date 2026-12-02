- **Windows remote commands now keep checking the car until the requested state is visible.** Observable commands poll after delivery and stop when fresh telemetry confirms the change or
  the five-minute confirmation window closes; commands without a proving reading remain
  acknowledgement-only.
