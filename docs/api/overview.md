# API overview

Hisingen reads vehicle data from Polestar and Volvo and turns both into one `VehicleState`. This page compares the two integrations and links to the details.

| | Polestar | Volvo |
|---|---|---|
| Interface | The services behind Polestar's own app, and the documented [Developer Portal](polestar-developer-portal.md) for read-only data | The documented Volvo Cars developer APIs |
| Protocols | OIDC, GraphQL, gRPC, REST | OAuth 2.0, REST |
| Remote commands | Through the consumer services only | Through the Connected Vehicle API |
| Main risk | The consumer services have no published contract and can change without notice | Depends on API version, API products and approved permissions |
| Details | [Polestar](polestar.md) | [Volvo](volvo.md) |

Home chargers, Tibber, the Perific house meter, and the price and carbon services are independent of both. See [Chargers and prices](chargers-and-prices.md). [System context](../architecture/system-context.md) lists every host the app contacts.

## API confidence

Volvo documents its APIs. For Polestar's consumer services, the documentation uses these terms for how well a behaviour is understood. They are Hisingen's own assessment, not Polestar's.

| Term | Meaning |
|---|---|
| Verified | Confirmed in real use or by repeated responses |
| Strongly inferred | Observed consistently, but not documented |
| Experimental | Few observations, or likely to change |
| Unknown | Not enough evidence for a claim |

A capability can be verified on one model and unknown on another. See the [capability matrix](../domain/capability-matrix.md).

## Rules for provider code

- Wire formats stay inside `Services/API/`. Responses are translated into the shared domain.
- A missing value stays missing. It is not replaced with zero, "closed" or "locked".
- An optional request runs only when its feature is on.
- A failed optional request affects its own field. A session failure stops the refresh.
- A command is sent only if the provider implementation, the car's capabilities and the user's settings all allow it.
- An accepted command is not a completed one. Only fresh telemetry confirms the result.
- Rate limits and cooldowns apply to every request, manual refreshes included.
- Changes to a response format need a sanitized fixture. Raw captures, tokens, VINs and coordinates must never be committed.

## Reference

| Topic | Page |
|---|---|
| Sign-in, sessions and sign-out | [Authentication](authentication.md) |
| Which call supplies which field or command | [Field mappings](field-mappings.md) |
| Status codes, retries and cooldowns | [Errors and rate limits](errors-and-rate-limits.md) |
| The interface both providers implement | [Providers](../architecture/providers.md) |

Hisingen is not affiliated with or endorsed by Polestar Performance AB or Volvo Car Corporation.
