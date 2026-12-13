- **An idle Windows app no longer re-hashes its preferences database on every read.** The
  validated database stamp is now leased for half a second, so the hundreds of preference
  reads in each idle present reuse it instead of hashing the whole database and WAL every
  time; writes made by the app itself still take effect immediately, and a change from
  outside the app is picked up when the lease expires.
