# Authentication

How Hisingen signs in to Polestar and Volvo, keeps the session, and ends it. Hisingen has no account system or authentication server. Credentials go directly to the provider they belong to.

[Keychain](../security/keychain.md) lists what is stored. [Chargers and prices](chargers-and-prices.md) covers sign-in for home chargers.

## Protections shared by both providers

- **PKCE:** each sign-in creates a random verifier and sends only its SHA-256 challenge. The verifier stays in memory, so an intercepted authorization code cannot be exchanged. The code is in `Sources/Hisingen/Support/PKCE.swift`.
- **State:** each request carries a new `state` value. A callback with a missing or different value is rejected before the token exchange.
- **Redirects:** Hisingen accepts only the redirect that the active sign-in expects.
- **Storage:** refresh tokens and other secrets that must survive a restart are in the Keychain. Access tokens stay in memory.
- **Isolation:** credentials for one brand are never sent to the other, and signing out of one leaves the other alone.

## Polestar

Polestar's consumer sign-in is not a published third-party interface. A change to its sign-in page, redirects or permissions can require an update to Hisingen.

### Authentication flow

```mermaid
sequenceDiagram
    participant User
    participant App as Hisingen
    participant ID as Polestar ID

    App->>App: Create PKCE verifier, challenge and state
    App->>ID: Start authorization
    User->>ID: Sign in
    ID-->>App: Callback with an authorization code
    App->>App: Check the redirect and state
    App->>ID: Exchange the code with the verifier
    ID-->>App: Access and refresh tokens
    App->>App: Store the refresh token in the Keychain
```

The user can sign in on Polestar's own page in an embedded browser, or enter an email address and password. Each browser attempt has a separate cookie store. After a successful password sign-in, Hisingen deletes the stored password.

### Two grants

Polestar accepts different OAuth clients for reading data and for sending commands. Hisingen therefore holds a session grant and, if the user authorizes remote commands, a separate command grant. Before it enables commands, it checks that both belong to the same account. If it cannot confirm that, commands stay off. [Field mappings](field-mappings.md) shows which grant each command uses, and [Remote controls](../remote-controls.md#authorizing-remote-commands-polestar) describes the steps for the user.

### Developer Portal

The [Developer Portal](polestar-developer-portal.md) connection uses client credentials that the owner creates. It is read-only and has no password.

## Volvo

Volvo sign-in uses the documented OAuth 2.0 authorization code flow in the user's normal browser.

### Volvo authorization flow

```mermaid
sequenceDiagram
    participant User
    participant App as Hisingen
    participant Volvo as Volvo ID
    participant Bridge as Callback page

    App->>App: Create PKCE verifier, challenge and state
    App->>Volvo: Open the authorization page in the browser
    User->>Volvo: Sign in and approve
    Volvo-->>Bridge: HTTPS callback
    Bridge-->>App: hisingen:// link with the same parameters
    App->>App: Check that a sign-in is pending, and check state
    App->>Volvo: Exchange the code with the verifier
    Volvo-->>App: Access and refresh tokens
    App->>App: Store the session in the Keychain
```

A new sign-in ends any earlier one that is still waiting.

### Why an HTTPS callback bridge is required

Volvo accepts only HTTP(S) redirect addresses, while a Mac app receives links through its own URL scheme. The registered address is therefore a static page:

```text
https://nicolaskheirallah.github.io/Hisingen/oauth-callback.html
```

The page forwards the callback parameters to `hisingen://`. It does not exchange tokens or store anything. Its source is `site/oauth-callback.html`.

### Developer application

Every Volvo request carries an API key as well as the user's access token. A release build includes Hisingen's own Volvo application, so most users only sign in. A user can enter the client ID, client secret and API key of their own [Volvo developer application](https://developer.volvocars.com/) in Settings instead. The secret and key are kept in the Keychain. The client ID is an identifier, not a secret, and is stored as a preference.

### Scopes

The normal sign-in requests the Connected Vehicle and Energy read scopes. Locking, unlocking, honk and flash, engine start and location need scopes that Volvo approves for each application. Hisingen requests them only after the user turns on **Approved Volvo permissions** and signs in again. A 403 can therefore mean that the application lacks a product or permission, and not that something is wrong in Hisingen. See [Volvo](volvo.md).

## Sessions

`SessionManager.restore` resumes a session at launch and after a network failure. It uses the stored refresh token first. A stored Polestar password is used only after the provider has rejected the token.

Tokens are refreshed before they expire, and after a response says that one is no longer valid. Callers that need a refresh at the same time share one request. A result that arrives after a newer sign-in is discarded.

When a provider rejects the refresh token, Hisingen marks the session as ended and asks the user to sign in. It does not retry a rejected credential. Network and server errors use the normal [backoff](../architecture/refresh-system.md#retry--backoff).

## Sign-out

Sign-out removes the tokens, passwords and pending requests of that provider from memory and the Keychain, then asks the provider to revoke the session. The local removal does not depend on that request succeeding. Vehicle history is kept unless the user has chosen to erase it at sign-out.

## Logging

Passwords, client secrets, API keys, tokens, authorization codes and PKCE verifiers must never be logged. Log the operation and the type of failure. This applies to test output, CI logs and diagnostic exports as well. See [Logging](../architecture/logging.md#privacy-rules).

## Changing authentication code

Treat every change here as a security change. Keep the protections above, add tests for callback validation and for failure, and check that sign-out still removes everything. Tests use invented values such as `fixture-access-token-not-real`. Live tests are opt-in and read credentials from the environment. See [Testing strategy](../testing/strategy.md).
