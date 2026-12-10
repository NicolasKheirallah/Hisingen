- **The vehicle domain no longer imports the Network framework, and the Polestar capability
  reader is split by family.** Host parsing moved to Support so the Domain layer's dependency
  rule holds literally, and the 1,620-line gRPC capabilities file is now validators and
  transport fetchers, charging and climate fetchers, and parsers in three files.
