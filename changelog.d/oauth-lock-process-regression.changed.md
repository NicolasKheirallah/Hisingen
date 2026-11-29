- **OAuth refresh tests cover contention across processes.** A separate process holds the lock
  so the test can verify that refresh waits until the lock is available.
