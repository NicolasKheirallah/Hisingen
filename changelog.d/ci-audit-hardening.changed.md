- **CI now preserves every merged commit and reduces advisory runner contention.** Main
  runs use commit-specific concurrency, PRs no longer launch CodeQL, and manual CI skips
  packaging. Production release code runs only from trusted `main`, with distribution
  credentials validated only in the jobs that use them.
