- **Polestar sign-in supports the Keycloak page now used by Polestar ID.** Hisingen reads the
  page's login action and submits account credentials there while retaining the legacy
  PingFederate flow for older sign-in pages. Invalid passwords still get the credential error,
  and added verification steps open the existing interactive sign-in fallback.
