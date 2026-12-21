- **Polestar Developer Portal timers showed the wrong time.** A climate timer set for 05:30 read as
  06:30 because the portal's `utc0` flag was applied on top of the car's own time zone offset, and
  a timer set on the hour lost its minutes. The offset now decides, and a missing minute is zero.
