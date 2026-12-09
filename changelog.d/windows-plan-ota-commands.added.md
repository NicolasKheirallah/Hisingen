- **Windows can schedule, install and cancel a Polestar software update.** The three writes read
  the update id from GetSoftwareInfo (or the scheduler's own schedule), send to
  ota_mobcache.SchedulerService with the car's read grant, and refuse an update the car has not
  finished downloading before anything reaches it.
