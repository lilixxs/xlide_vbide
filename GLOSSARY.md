# Glossary

Shared domain terms for how XLIDE stores, backs up, and syncs user preferences.

## Source Sync

Exporting and importing VBA module source code between an Office project and a folder or Git repository. Separate from **Settings Backup & Sync**.

## Settings Backup & Sync

Exporting, importing, and syncing portable XLIDE user preferences across machines through local backup files or a cloud backend.

## Portable Settings Snapshot

A validated, versioned snapshot of portable editor preferences and optional workspace preferences. Excludes machine-local project paths, security capability switches, source-sync engine choices, native window bounds, skipped update markers, source-sync mappings, and all connection credentials.

## Sync Scope

The optional preference categories a user chooses to include in local backups and cloud sync snapshots: custom themes, keybinding overrides, pinned toolbar items, analysis rule overrides, snippets, and pane layout. Core editor settings are always included.

## Sync Baseline

The last snapshot that both local settings and the cloud backup agreed on, saved locally per cloud backend after a successful sync. Acts as the common ancestor in a three-way comparison to tell one-sided edits apart from real conflicts.

## Three-Way Conflict

A difference where local settings and the cloud backup changed the same setting or entry to different values since the **Sync Baseline** (or disagree with no baseline). Conflicts must be resolved explicitly in the Merge Check dialog before applying.

## Encrypted Sync Envelope

An authenticated ciphertext wrapper whose encryption key is derived from the user's passphrase. Used when cloud configuration encryption is enabled.

## Connection Credential

Authentication secrets for a cloud backend (WebDAV app password or GitHub Personal Access Token) and remembered encryption passphrases. Protected locally on the device and never included in a backup or sync snapshot.
