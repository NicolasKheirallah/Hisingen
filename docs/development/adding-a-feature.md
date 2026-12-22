# Adding a vehicle feature

How to add an optional reading that one or both providers can supply. `batteryDiagnostics` is a complete example to read alongside this page: follow it from the domain type through the provider, the merge and the card.

1. **Find the source.** Check which provider returns the value and how certain that is, using the terms in [API confidence](../api/overview.md#api-confidence). For Volvo, use the API reference at developer.volvocars.com.
2. **Set the default.** If the feature needs a capability, add it to `VehicleCapabilityProfile.support(for:)`. Use `.backendDependent` unless a report from that model shows that it works. This table is the only place for defaults by model.
3. **Add the domain value.** Put it in the matching type in `Domain/`, then in `VehicleState`: stored property, initializer, coding keys and decoder. To store it on disk, also add it to `cacheableCopy`. A value that is missing there is not stored. See [Persistence](../architecture/persistence.md#vehiclestatecacheablecopy).
4. **Add an `AppFeature`,** if the user should be able to turn it off. Add its title and description, and decide whether it belongs in `FeatureSelection.default`. The feature controls both the request and the card.
5. **Read it in the provider.** Add the request and a DTO in `Services/API/`. Wrap an optional request in `optionalCapability` (Polestar) or `optional` (Volvo), so that a failure affects this field only.
6. **Record the capability.** After a successful reading, record `.supported`. Record `.unavailable` only when the provider says so explicitly. A failed request is not evidence. See [Capabilities](../architecture/capabilities.md).
7. **Merge it.** Add it to `VehicleState.mergingLastKnown(from:features:)` with the rules in [Merging](../architecture/data-flow.md#merging).
8. **Test it.** Add a sanitized fixture and a decode test. Add a unit test if the field affects merging or capabilities.
9. **Show it.** Add a row or card under `UI/`, controlled by the feature and the capability. Without data, hide it or show it as not reported. Never show zero.
10. **Document it.** Update [Field mappings](../api/field-mappings.md), and the [capability matrix](../domain/capability-matrix.md) if you added a capability. If the value is sensitive, update the [privacy policy](../../PRIVACY.md) and [Privacy architecture](../security/privacy.md). Add a changelog fragment.
