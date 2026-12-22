# Native macOS updater

Hisingen for macOS updates itself with [Sparkle](https://sparkle-project.org) 2.10.1. `UpdateService` is the only part of the app that uses it. Homebrew users can update with Homebrew instead. Windows is described in [Windows releases](windows/RELEASES.md).

## What the user sees

Hisingen checks once a day by default and does not download automatically. Both are settings. Sparkle's window shows the new version, date, size and release notes, with **Install and Relaunch**, **Later** and **Skip This Version**. It opens from the application menu, the context menu and the update badge.

An update replaces only the app. Settings, accounts, Keychain items and history are stored elsewhere and are kept.

## Versions

`CFBundleShortVersionString` is the version shown to users. Sparkle compares `CFBundleVersion`, an integer that the release process increases for every build. All releases use the default channel, and there is no beta channel.

## Security model

| Protection | How it works |
|---|---|
| Signed feed and notes | `SURequireSignedFeed` requires a valid Ed25519 signature on the HTTPS appcast and the release notes |
| Signed archive | `SUVerifyUpdateBeforeExtraction` checks the archive's signature before it is unpacked |
| Embedded key | `SUPublicEDKey` is added to distributable builds only |
| Apple signing | Sparkle checks the code signature of the new app. Releases are signed with Developer ID and notarized. |

`Scripts/verify-updater.mjs` checks the feed, archive and notes against the key inside the final app before publication. It also compares lengths, version, build and addresses. Its self-tests confirm that changed files are rejected.

## Packaging

`make app` copies `Sparkle.framework` into `Contents/Frameworks` and signs the bundle. `verify-updater.mjs configuration` rejects a public key that is not exactly 32 bytes. The smoke test in release validation confirms that the framework loads. See [Building and validating](operations/build.md).

## Release operation

The release workflow signs the app archive, creates the appcast and notes, verifies them, publishes the GitHub release and then deploys the feed to GitHub Pages. It fails if a signing or notarization credential is missing. See [Releases](operations/releases.md).

Pages serves two files that installed apps depend on: `site/updates/appcast.xml`, the address in `SUFeedURL`, and `site/oauth-callback.html`, used for Volvo sign-in. `pages.yml` checks that both exist before it deploys.

Release notes come from the changelog section for the exact version. A missing or empty section stops the release.

### Setting up the signing key

This is needed once for a repository.

1. Run Sparkle's `bin/generate_keys` on a secure Mac.
2. Store the public key as the secret `SPARKLE_PUBLIC_ED_KEY`.
3. Export the private key with `generate_keys -x sparkle-private.key` and store the file's contents as `SPARKLE_PRIVATE_ED_KEY`. It is already base64, so do not encode it again. Keep an offline copy and delete the exported file.
4. Set the repository variable `SPARKLE_TOOLS_SHA256` to the SHA-256 of `Sparkle-2.10.1.tar.xz`.

CI stops if the two keys do not match. Installed apps trust the key they contain, so a new key needs a migration release.

## Failure behavior

If the network, feed, download, signature or installation fails, the installed version stays in place. Sparkle shows an error when the user started the check. `UpdateService` changes a check that is in progress to failed and offers a retry. A late error does not replace the state of an update that was already found or downloaded.

Errors are logged under the `updates` category without secrets.

## Audit of the retired updater

Early releases used `UpdateChecker`, which compared version tags from the GitHub Releases API once a day and sent the user to a download page. It did not authenticate the downloaded archive. Sparkle replaced it for that reason, and the old code has been removed.
