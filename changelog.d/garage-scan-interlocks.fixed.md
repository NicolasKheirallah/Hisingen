- **The garage scan ignored sleep, a dropped network and sleeping cars.** A pass could start while the Mac was
  going to sleep or had no network path, and it asked every parked car for the same old reading every
  five minutes. A pass now waits out sleep and a missing network, runs once 20 seconds after wake, and
  skips a car whose last reading was old for 30 minutes.
