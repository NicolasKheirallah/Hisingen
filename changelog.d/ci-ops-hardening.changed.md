- **CI no longer depends on hosted Intel runners, and release versions cannot drift apart.**
  The x86_64 build, test and packaging legs now cross-build on arm64 runners after the Intel
  retirement, branch protection defaults to the ci-required aggregate, the appcast seed matches
  the published feed, and a portable check fails when the prepared changelog and bundle versions
  disagree.
