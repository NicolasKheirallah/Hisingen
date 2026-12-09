- **A failed Windows update is now retryable and reports its phase.** Check and install run
  through the shared `WindowsUpdateChannel` state machine, expose progress and the last redacted
  error, and keep a refused download or install in `Failed` so the next attempt can resume
  instead of dead-ending. Automatic checks respect the stored interval and never start a second
  download while one is installing.
