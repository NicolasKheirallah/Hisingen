- **The Windows CLI now speaks one JSON dialect and accepts a VIN suffix.** Vehicle rows use
  camelCase, write results carry the resolved vehicle name and provider outcome, a rejected parse
  repeats the usage block, and `--vin` matches a suffix or the selected car's name. The text list
  also shows each command's state, gate reasons and refresh note instead of only the heading.
