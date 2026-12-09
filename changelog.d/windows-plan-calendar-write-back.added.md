- **Windows Plan can add schedules to the reader's own calendar.** The opt-in write-back
  creates one event per active schedule in a Hisingen calendar, stores a stable key in the event
  note so a refresh or relaunch cannot add it twice, cancels when the page closes or the opt-in is
  switched off, and reports an unavailable calendar instead of retrying into a duplicate.
