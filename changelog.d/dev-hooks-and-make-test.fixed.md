- **The pre-commit hook carried a dead check, and `make test` used live credentials.** The hook
  dropped an unused `case` and writes its localization log through `mktemp`. `make test` now defaults
  to `HISINGEN_BUILD_CONFIGURATION=fixture`, matching the documented command, unless the caller names
  another configuration.
