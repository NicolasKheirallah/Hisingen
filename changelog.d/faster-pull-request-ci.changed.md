- **Pull-request CI now avoids redundant and premature work.** Drafts wait for the
  ready-for-review transition, and ready pull requests no longer repeat release packaging.
  Both native test architectures still run for ready code changes, while packaging remains
  required for main and merge-group runs.
