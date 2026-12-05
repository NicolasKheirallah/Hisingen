- **Home chargers ignored a date-form `Retry-After`, and NexBlue hid its own errors.** Direct chargers
  parsed only delta-seconds, so a date header became "no wait". They now use the shared
  `ServiceResponseClassifier.retryAfter`. An unclassified NexBlue failure keeps the vendor message
  instead of an empty one.
