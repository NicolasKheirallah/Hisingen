OUTPUT_DIR ?= releases
APP     ?= $(OUTPUT_DIR)/Hisingen.app
BINARY  = .build/release/Hisingen
# The widget extension binary SwiftPM builds beside the app; the .appex bundle is
# hand-assembled from it inside $(APP)/Contents/PlugIns the same way the .app is.
WIDGET_BINARY = .build/release/HisingenWidget
WIDGET_APPEX = $(APP)/Contents/PlugIns/HisingenWidget.appex
WIDGET_INFO_PLIST = Resources/HisingenWidget-Info.plist
DMG     ?= $(OUTPUT_DIR)/Hisingen.dmg
ZIP     ?= $(OUTPUT_DIR)/Hisingen.zip
DMG_STAGING ?= $(OUTPUT_DIR)/dmg-staging
RESOURCE_BUNDLE = Hisingen_Hisingen.bundle
SYMBOLS_DIR = .build/symbols
SYMBOLS_ZIP ?= $(OUTPUT_DIR)/Hisingen-symbols.zip
# Sparkle is a binary SwiftPM target. It is copied beside a normal build product, but a
# universal build uses separate scratch paths, so resolve it from whichever build produced it.
# Keep this recursively expanded: a clean `make app` resolves SwiftPM artifacts only after
# the `build` prerequisite has completed. Prefer the framework SwiftPM placed beside the
# binary just built; fall back to the first found across scratch trees (universal packaging).
SPARKLE_FRAMEWORK = $(shell b=$$(swift build -c release --show-bin-path 2>/dev/null); if [ -n "$$b" ] && [ -d "$$b/Sparkle.framework" ]; then echo "$$b/Sparkle.framework"; else find .build .build-arm64 .build-x86_64 -type d -name Sparkle.framework -print 2>/dev/null | head -n 1; fi)
# The SwiftPM binary artifact carries Sparkle's full LICENSE, which its bundled components require
# redistributed with the framework.
SPARKLE_LICENSE = $(shell find .build .build-arm64 .build-x86_64 -path '*artifacts/sparkle/Sparkle/LICENSE' -print 2>/dev/null | head -n 1)

# Code-signing identity resolution.
# Auto-detects local developer certificate or provisions "Hisingen Development"
# so macOS remembers Keychain & Accessibility permissions across rebuilds.
AUTODETECTED_IDENTITY := $(shell sh Scripts/signing-identity.sh)
IDENTITY ?= $(if $(AUTODETECTED_IDENTITY),$(AUTODETECTED_IDENTITY),Hisingen Development)
PROVISIONING_PROFILE ?=
SWIFT_FLAGS ?=
ARGS ?=

# SwiftUI's @State macros need the plugin shipped with full Xcode. CI uses the pinned
# version in .github/ci-toolchain.json; local builds use the selected Xcode or the newest
# installed version. Set XCODE_VERSION to request a specific version.
SELECTED_XCODE := $(shell sh Scripts/select-xcode.sh | sed -n 's/^Selected Xcode developer directory: //p')
ifneq ($(strip $(SELECTED_XCODE)),)
DEVELOPER_DIR := $(SELECTED_XCODE)
export DEVELOPER_DIR
endif

# Notarization. Developer ID-signed builds are submitted to Apple's notary
# service and stapled right after signing (see Scripts/notarize.sh), matching
# what the release workflow does in CI. Credentials come from a notarytool
# keychain profile or the NOTARY_* environment variables. Set NOTARIZE=never
# to skip, NOTARIZE=require to fail when credentials are missing.
NOTARIZE ?= auto
NOTARYTOOL_PROFILE ?= hisingen-notary
export NOTARIZE
export NOTARYTOOL_PROFILE

.PHONY: all dist ci doctor build build-arch lipo-universal package-universal universal app app-universal symbols dmg package-dmg notarize run test clean release setup-cert inject-secrets hooks

## Default target: build both .app bundle and .dmg installer
all: dmg

dist: dmg

## Run the full ci.yml job set locally — lint, docs, uncommitted-input checks,
## build, tests, repository validation, and ad-hoc bundle/DMG validation.
## Complete concurrency checking and the Swift 6 language mode are declared in
## Package.swift, so every build path is checked without extra flags here.
ci:
	sh Scripts/ci-local.sh

doctor:
	sh Scripts/doctor.sh

inject-secrets:
	sh Scripts/inject-secrets.sh

setup-cert:
	sh Scripts/setup-dev-cert.sh

## Install this repository's git hooks (a pre-commit gate for localization and docs links).
## Hooks are per clone, so a fresh checkout runs this once; re-run after a hook changes.
hooks:
	sh Scripts/install-hooks.sh

## Build the release binary
build: doctor inject-secrets
	swift build -c release --force-resolved-versions $(SWIFT_FLAGS)

## Build one architecture into its own scratch directory, so SwiftPM never reuses artifacts
## from the other one. CI runs each architecture on its own runner and merges them afterwards.
build-arch: doctor inject-secrets
	@case "$(ARCH)" in arm64|x86_64) ;; *) echo "Set ARCH=arm64 or ARCH=x86_64" >&2; exit 2 ;; esac
	swift build -c release --force-resolved-versions --arch $(ARCH) --scratch-path .build-$(ARCH) $(SWIFT_FLAGS)
	@bin="$$(swift build -c release --arch $(ARCH) --scratch-path .build-$(ARCH) --show-bin-path)"; \
	case "$$bin" in \
		*/.build-$(ARCH)/$(ARCH)-apple-macosx/release) ;; \
		*) echo "Unexpected SwiftPM output layout: $$bin" >&2; exit 1 ;; \
	esac; \
	for product in Hisingen HisingenWidget; do \
		test -x "$$bin/$$product" || { echo "Missing $$bin/$$product" >&2; exit 1; }; \
	done

## Merge two per-architecture builds into the single binary the app bundle packages.
lipo-universal:
	@for arch in arm64 x86_64; do \
		for product in Hisingen HisingenWidget; do \
			test -x ".build-$$arch/$$arch-apple-macosx/release/$$product" || { echo "Missing the $$arch $$product build; run make build-arch ARCH=$$arch" >&2; exit 1; }; \
		done; \
	done
	mkdir -p .build/release
	lipo -create \
		.build-arm64/arm64-apple-macosx/release/Hisingen \
		.build-x86_64/x86_64-apple-macosx/release/Hisingen \
		-output $(BINARY)
	lipo $(BINARY) -verify_arch arm64 x86_64
	lipo -create \
		.build-arm64/arm64-apple-macosx/release/HisingenWidget \
		.build-x86_64/x86_64-apple-macosx/release/HisingenWidget \
		-output $(WIDGET_BINARY)
	lipo $(WIDGET_BINARY) -verify_arch arm64 x86_64

## Build a universal binary for distribution.
universal: doctor inject-secrets
	$(MAKE) build-arch ARCH=arm64
	$(MAKE) build-arch ARCH=x86_64
	$(MAKE) lipo-universal

## Assemble a proper .app bundle (needed for launch-at-login) and sign it
app: $(if $(SKIP_BUILD),,build)
	plutil -lint Resources/Info.plist
	rm -rf $(APP)
	mkdir -p $(APP)/Contents/MacOS $(APP)/Contents/Resources $(APP)/Contents/Frameworks
	cp $(BINARY) $(APP)/Contents/MacOS/Hisingen
	@# More than half of the linked binary is a local symbol table nothing reads at run time. Only
	@# the bundled copy is stripped: $(BINARY) keeps its symbols for `make symbols`, and this has
	@# to happen before signing.
	strip -rSTx $(APP)/Contents/MacOS/Hisingen
	cp Resources/Info.plist $(APP)/Contents/Info.plist
	sh Scripts/configure-updater.sh $(APP)/Contents/Info.plist
	cp Resources/Hisingen.icns $(APP)/Contents/Resources/Hisingen.icns
	sh Scripts/compile-app-icon.sh $(APP)/Contents
	cp Resources/Hisingen.sdef $(APP)/Contents/Resources/Hisingen.sdef
	cp LICENSE THIRD_PARTY_NOTICES.md $(APP)/Contents/Resources/
	@case "$(IDENTITY)" in *"Developer ID"*) test -f "$(SPARKLE_LICENSE)" || { echo "error: Sparkle LICENSE not found for a Developer ID build" >&2; exit 1; } ;; esac
	@if [ -n "$(SPARKLE_LICENSE)" ] && [ -f "$(SPARKLE_LICENSE)" ]; then \
		cp "$(SPARKLE_LICENSE)" "$(APP)/Contents/Resources/Sparkle-LICENSE.txt"; \
	else \
		echo "warning: Sparkle LICENSE not found; Sparkle-LICENSE.txt not bundled" >&2; \
	fi
	mkdir -p $(APP)/Contents/Resources/$(RESOURCE_BUNDLE)
	cp -R Sources/Hisingen/Resources/. $(APP)/Contents/Resources/$(RESOURCE_BUNDLE)/
	cp -R Sources/Hisingen/Resources/. $(APP)/Contents/Resources/
	@# App Intents metadata. SwiftPM cannot ask the compiler for the constant values the processor
	@# reads, so a build step produces them; without this bundle Shortcuts, Siri, the Focus filter
	@# and interactive widget buttons cannot discover any intent. SKIP_APPINTENTS=1 leaves it out.
	@if [ -n "$(SKIP_APPINTENTS)" ]; then \
		echo "note: App Intents metadata skipped; Shortcuts will not list this build's intents" >&2; \
	else \
		sh Scripts/generate-appintents-metadata.sh --output "$(APP)/Contents/Resources/Metadata.appintents"; \
	fi
	@if [ -n "$(SPARKLE_FRAMEWORK)" ] && [ -d "$(SPARKLE_FRAMEWORK)" ]; then \
		cp -R "$(SPARKLE_FRAMEWORK)" "$(APP)/Contents/Frameworks/"; \
	else \
		echo "Sparkle.framework was not produced by SwiftPM" >&2; exit 1; \
	fi
	@if ! otool -l "$(APP)/Contents/MacOS/Hisingen" | grep -Fq '@executable_path/../Frameworks'; then \
		install_name_tool -add_rpath '@executable_path/../Frameworks' "$(APP)/Contents/MacOS/Hisingen"; \
	fi
	plutil -lint $(WIDGET_INFO_PLIST)
	mkdir -p $(WIDGET_APPEX)/Contents/MacOS $(WIDGET_APPEX)/Contents/Resources
	cp $(WIDGET_BINARY) $(WIDGET_APPEX)/Contents/MacOS/HisingenWidget
	strip -rSTx $(WIDGET_APPEX)/Contents/MacOS/HisingenWidget
	cp $(WIDGET_INFO_PLIST) $(WIDGET_APPEX)/Contents/Info.plist
	@# Keep the appex version strings in lockstep with the app's, so no validation ever
	@# sees a pair that disagrees.
	@v=$$(plutil -extract CFBundleShortVersionString raw -o - Resources/Info.plist); \
	b=$$(plutil -extract CFBundleVersion raw -o - Resources/Info.plist); \
	plutil -replace CFBundleShortVersionString -string "$$v" $(WIDGET_APPEX)/Contents/Info.plist; \
	plutil -replace CFBundleVersion -string "$$b" $(WIDGET_APPEX)/Contents/Info.plist
	@# The widget resolves its strings against its own bundle, so it carries the same
	@# language tables the app ships.
	cp -R Sources/Hisingen/Resources/*.lproj $(WIDGET_APPEX)/Contents/Resources/
	@# App Intents metadata for the extension. The widget-facing intents live in the shared
	@# HisingenIntents target, which both binaries link; the processor folds that module's
	@# metadata into the extension bundle so a button can resolve the same intent the app runs.
	@if [ -n "$(SKIP_APPINTENTS)" ]; then \
		echo "note: widget App Intents metadata skipped; interactive buttons will not run" >&2; \
	else \
		sh Scripts/generate-widget-appintents-metadata.sh --appex "$(WIDGET_APPEX)"; \
	fi
	@# The extension signs first with its own entitlements, then the app signs without
	@# --deep so this signature survives: codesign's --deep would push the app's
	@# entitlements into every nested bundle ("almost never what you want" per its man
	@# page). Sparkle arrives ad-hoc signed, so a production build re-signs its nested
	@# code with this identity before signing the app around it.
ifeq ($(IDENTITY),-)
	codesign --force -s - --entitlements Resources/HisingenWidget.entitlements $(WIDGET_APPEX)
	codesign --force -s - --entitlements Resources/Hisingen.entitlements $(APP)
	@echo "⚠️  Self-signed (ad-hoc) build — this identity changes on every rebuild, so macOS will re-prompt for Keychain/Accessibility access each time you rebuild. Pass IDENTITY=\"<your cert name>\" or run 'make setup-cert' to avoid repeated prompts."
else
	@if ! security find-identity -v -p codesigning 2>/dev/null | grep -Fq "\"$(IDENTITY)\""; then \
		if [ "$(IDENTITY)" = "Hisingen Development" ]; then sh Scripts/setup-dev-cert.sh; \
		else echo "Requested signing identity is unavailable: $(IDENTITY)" >&2; exit 1; fi; \
	fi
ifneq (,$(findstring Developer ID,$(IDENTITY)))
	@# Sparkle ships its helpers ad-hoc signed. Apple's notary requires a Developer ID
	@# signature with a secure timestamp on every executable in the bundle, so each one is
	@# re-signed here, innermost first, then the framework that contains them, then the app.
	@for nested in \
		"$(APP)/Contents/Frameworks/Sparkle.framework/Versions/B/XPCServices/Downloader.xpc" \
		"$(APP)/Contents/Frameworks/Sparkle.framework/Versions/B/XPCServices/Installer.xpc" \
		"$(APP)/Contents/Frameworks/Sparkle.framework/Versions/B/Updater.app" \
		"$(APP)/Contents/Frameworks/Sparkle.framework/Versions/B/Autoupdate"; do \
		codesign --force --options runtime --timestamp -s "$(IDENTITY)" "$$nested" || exit 1; \
	done
	codesign --force --options runtime --timestamp -s "$(IDENTITY)" "$(APP)/Contents/Frameworks/Sparkle.framework/Versions/B/Sparkle"
	codesign --force --options runtime --timestamp -s "$(IDENTITY)" "$(APP)/Contents/Frameworks/Sparkle.framework"
	codesign --force --options runtime --timestamp -s "$(IDENTITY)" --entitlements Resources/HisingenWidget.entitlements $(WIDGET_APPEX)
	@# PROVISIONING_PROFILE=<path> moves the app's secrets to the data protection keychain.
	@entitlements=$$(mktemp "$${TMPDIR:-/tmp}/hisingen-entitlements.XXXXXX"); \
	trap 'rm -f "$$entitlements"' EXIT; \
	PROVISIONING_PROFILE="$(PROVISIONING_PROFILE)" sh Scripts/app-entitlements.sh "$(APP)" "$$entitlements" && \
	codesign --force --options runtime --timestamp -s "$(IDENTITY)" --entitlements "$$entitlements" $(APP)
	@echo "✅ Signed with Developer ID identity \"$(IDENTITY)\" — production signing."
	sh Scripts/notarize.sh $(APP)
else
	codesign --force -s "$(IDENTITY)" --entitlements Resources/HisingenWidget.entitlements $(WIDGET_APPEX)
	codesign --force -s "$(IDENTITY)" --entitlements Resources/Hisingen.entitlements $(APP)
	@echo "✅ Signed with stable local identity \"$(IDENTITY)\" — persistent across rebuilds (Keychain & Accessibility permissions remembered)."
endif
endif
	codesign --verify --deep --strict $(APP)
	@echo "Done → open $(APP)  (or move it to /Applications)"

app-universal: universal
	$(MAKE) app SKIP_BUILD=1 IDENTITY="$(IDENTITY)"

## Collect debug symbols for the binaries just built, to read crash reports from the stripped app.
## Run it where they were compiled: the symbols come from the object files in the scratch directories.
symbols:
	mkdir -p $(SYMBOLS_DIR) $(dir $(SYMBOLS_ZIP))
	dsymutil $(BINARY) -o $(SYMBOLS_DIR)/Hisingen.app.dSYM
	dsymutil $(WIDGET_BINARY) -o $(SYMBOLS_DIR)/HisingenWidget.appex.dSYM
	ditto -c -k $(SYMBOLS_DIR) $(SYMBOLS_ZIP)
	@echo "Done → $(SYMBOLS_ZIP)"

## Bundle per-architecture builds produced elsewhere (CI builds each on a native runner).
package-universal: lipo-universal
	$(MAKE) app SKIP_BUILD=1 IDENTITY="$(IDENTITY)"

## Notarize and staple an already-built app bundle and disk image
notarize:
	@if [ ! -d "$(APP)" ]; then echo "$(APP) not found — run 'make app' first" >&2; exit 1; fi
	sh Scripts/notarize.sh $(APP)
	@if [ -f "$(DMG)" ]; then sh Scripts/notarize.sh $(DMG); fi

## Build the bundle before packaging, including under parallel make.
dmg: app
	$(MAKE) package-dmg

## Package an already signed/notarized bundle without rebuilding it.
package-dmg:
	@test -d "$(APP)" || { echo "$(APP) not found; run make app first" >&2; exit 1; }
	rm -rf $(DMG_STAGING) $(DMG)
	mkdir -p $(DMG_STAGING)
	cp -R $(APP) $(DMG_STAGING)/
	ln -s /Applications $(DMG_STAGING)/Applications
	@# Hosted runners can report "Resource busy" while disk arbitration settles.
	@# macOS 27 deprecates `hdiutil create` for `diskutil image create`, but macOS 15 and 26 ship a
	@# `diskutil image create` without --volumeName. Use it only where it advertises that option.
	@if diskutil image create from --help 2>&1 | grep -q -e '--volumeName'; then \
		image_creator=diskutil; \
	else \
		image_creator=hdiutil; \
	fi; \
	create_image() { \
		if [ "$$image_creator" = diskutil ]; then \
			diskutil image create from --volumeName Hisingen --format UDZO "$(DMG_STAGING)" "$(DMG)"; \
		else \
			hdiutil create -volname Hisingen -srcfolder "$(DMG_STAGING)" -ov -format UDZO "$(DMG)"; \
		fi; \
	}; \
	ok=0; for attempt in 1 2 3 4 5; do \
		if create_image; then \
			ok=1; break; \
		fi; \
		echo "Disk image creation attempt $$attempt failed; retrying in 5s" >&2; \
		sleep 5; \
	done; [ "$$ok" = 1 ] || { echo "Disk image creation still failing after 5 attempts" >&2; exit 1; }
	rm -rf $(DMG_STAGING)
ifneq (,$(findstring Developer ID,$(IDENTITY)))
	codesign --force --timestamp -s "$(IDENTITY)" $(DMG)
	sh Scripts/notarize.sh $(DMG)
endif
	@echo "Done → $(DMG)"

## Quick run without a bundle (launch-at-login disabled in this mode). The binary is signed
## with the app's identity first, so Keychain access carries over from the installed app.
run:
	sh Scripts/run-signed.sh

## Deterministic and credential-free unless the caller names another configuration, matching
## `Scripts/ci-checks.sh` and the documented test command.
test: export HISINGEN_BUILD_CONFIGURATION := $(or $(HISINGEN_BUILD_CONFIGURATION),fixture)
test: doctor inject-secrets
	# --no-parallel matches every other gate that runs this suite; see the comment in ci.yml.
	sh Scripts/test.sh --skip Live --no-parallel $(ARGS)

clean:
	rm -rf .build .build-arm64 .build-x86_64 $(APP) $(DMG) $(ZIP) $(DMG_STAGING) SHA256SUMS notarize-app.zip
	@rmdir $(OUTPUT_DIR) 2>/dev/null || true

## Prepare the shared release pull request: make release [VERSION=1.0.0 | patch | minor | major]
release:
	sh Scripts/release.sh $(VERSION)
