- **Session, settings and backup exports now run the privacy audit before writing.** A raw VIN,
  an unconsented coordinate or a token-shaped value blocks the document, the settings import
  rejects nested credential material, and a macOS backup that declares provenance is validated
  whole before any history row is written.
