- **Refresh-token rotation now has a generation and a cross-process lock.** One named mutex owns
  a token while it rotates, the lifecycle reloads the persisted rotation under that lock, and a
  refresh token that was already rotated is refused as a replay instead of being spent again.
