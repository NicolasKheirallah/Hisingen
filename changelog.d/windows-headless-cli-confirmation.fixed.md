- **A headless Windows CLI command needs only its explicit confirmation.** A command sent with
  `--confirm` from a terminal no longer waits for a window-bound prompt it cannot own; the running
  app still asks Windows Hello when it has a real owner window.
