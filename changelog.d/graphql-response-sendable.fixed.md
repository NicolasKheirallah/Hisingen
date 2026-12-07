- **The macOS app did not compile with the pinned Xcode 26.3.** The parallel telematics read
  returns a `GraphQLResponse` across actor isolation, so the response type is now `Sendable`
  whenever its payload is.
