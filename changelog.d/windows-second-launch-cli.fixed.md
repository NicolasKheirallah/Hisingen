- **A second launch hands off before it touches your data.** Starting Hisingen while it is already running
  now passes the launch to the open window without opening, migrating, erasing or pruning the local stores.
  `cli send` also reaches the running app and prints its result and exit code in the terminal.
  A command that was sent but not confirmed exits with code 6, so scripts never retry a command that may already have run.
