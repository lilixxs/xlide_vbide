import assert from "node:assert/strict";
import { importTsModule } from "./_bundle.mjs";

const { resolveMergeItemLabel } = await importTsModule("src/settingsSyncDialogs.ts");

// Direct known settings.json key resolves to its localized label.
assert.equal(
  resolveMergeItemLabel({
    id: "editor.vimMode",
    path: "editor.vimMode",
    group: "editor.vimMode",
    entryName: null,
    kind: "conflict",
    localValue: "false",
    remoteValue: "true",
    recommended: null,
  }),
  "Vim mode",
);

// Dynamic map entries combine localized group label with entry name.
assert.equal(
  resolveMergeItemLabel({
    id: "appearance.customThemes.nord",
    path: "appearance.customThemes.nord",
    group: "appearance.customThemes",
    entryName: "nord",
    kind: "added",
    localValue: "",
    remoteValue: "{}",
    recommended: "cloud",
  }),
  "Custom themes: nord",
);

assert.equal(
  resolveMergeItemLabel({
    id: "uiState.paneLayout",
    path: "uiState.paneLayout",
    group: "paneLayout",
    entryName: null,
    kind: "modified",
    localValue: "{}",
    remoteValue: "{}",
    recommended: "cloud",
  }),
  "Pane layout",
);

console.log("settings-backup-sync: 3 assertions passed");
