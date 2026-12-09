- **Windows can hand a charging plan to the Home Assistant component.** Preview, submit, cancel,
  pause, resume and status calls use `hisingen_home_charging`, a stored plan record defers the
  vehicle-side scheduler, and an accepted call without a readable plan status is reported as a
  failure instead of a success.
