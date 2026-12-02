- **Added a pure Windows refresh lifecycle policy.** Sleep, wake, network changes and rate-limit windows now share
  one decision table with the scheduler, covered by an exhaustive test matrix and scheduler cases for suspend during
  a rate limit, in-flight network loss, resume while offline, network flapping and rate limits after resume. Vehicle
  polling now uses the same 2/10/30-minute cadence as the refresh policy.
