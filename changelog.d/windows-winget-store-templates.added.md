- **Added development templates for the future winget and Store listings.** `Windows/packaging/winget/`
  holds a clearly labelled placeholder manifest and a field checklist, and
  `Windows/packaging/store/listing.md` lists what can be drafted now and what is blocked on the
  signed MSIX (M15) and the M16 distribution choice. No publisher identity, package identifier,
  download URL, hash, logo or screenshot is invented, and `winget validate` is expected to fail
  until real installer values exist.
