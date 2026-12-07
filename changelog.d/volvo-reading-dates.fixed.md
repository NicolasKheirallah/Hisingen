- **Volvo reading dates lost the hood, tailgate, sunroof and brake timestamps.** A second pass in the
  telemetry mapper overwrote the per-endpoint dates with a narrower subset and switched `max` to
  `min`, and it could erase a date outright. One pass now keeps every field, including the fuel and
  statistics fallbacks for battery and range.
