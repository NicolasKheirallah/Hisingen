# Adding a provider

What a third vehicle brand needs. For a home charger, see [Adding a charger source](adding-a-charger-source.md). Read [Providers](../architecture/providers.md) first.

## What already works

Polling, backoff, storage, notifications, authorization, merging and the views use `VehicleState` and `VehicleServiceError`, so they need no code for a new brand.

## What to implement

1. **Sign-in:** the brand's own flow, with separate Keychain accounts and preference keys. See [Authentication](../api/authentication.md).
2. **Discovery:** return a `CarSummary` for each car.
3. **Reading:** `fetchVehicleState` maps the brand's DTOs to `VehicleState`. DTOs stay in `Services/API/`. Wrap optional fields so that each can fail alone.
4. **Errors:** convert the brand's error type to `VehicleServiceError`.
5. **Models:** add the models to `VehicleModelFamily`, and their defaults to `VehicleCapabilityProfile.support(for:)`. Use `.backendDependent` where there is no evidence.
6. **Commands:** implement what the API supports and list it in `ProviderCommandCatalog`. Return `RemoteCommandError.unsupported` for the rest.
7. **Images,** if the brand has them, through `CarImageCache`.
8. **Tests:** decode tests with sanitized fixtures, and an opt-in live test that only reads.

## What to change in shared code

`VehicleBrand` has two cases. A third affects:

- every `switch` over the brand, which the compiler will list
- `ProviderRegistry`, which selects the provider for a brand
- the per-brand keys in `PreferencesStore`
- the account form and brand picker in Settings
- the few views that check for Volvo directly

Make this change first, as a separate pull request without new behaviour. Then add the provider.

Update the API, security and privacy documentation, and the list of hosts in [System context](../architecture/system-context.md).
