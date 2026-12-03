- **CI can now package a universal app after retrying failed jobs.** Architecture artifacts keep
  stable names, so a packaging retry downloads the successful ARM64 and Intel builds instead of
  searching for a retry-numbered pair that was never rebuilt.
