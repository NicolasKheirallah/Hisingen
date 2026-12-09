- **Polestar C3 reads now retry once after a refused bearer.** A 401 or 403 from a car-service
  read renews only the read grant and replays the detail reads with the replacement token; the
  read-host discovery can also fall back to the command grant, matching the command-profile
  ladder. A second refusal is reported instead of being treated as an empty reading.
