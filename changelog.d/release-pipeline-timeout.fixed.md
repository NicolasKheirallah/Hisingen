- **Production releases no longer stall while rebuilding a universal app after the tests.** A
  skipped diagnostic check cannot hide earlier exact-commit CI proof, fallback tests are retried
  once, and release architectures build in parallel before signing.
