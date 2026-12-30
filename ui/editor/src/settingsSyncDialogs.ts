/**
 * Child modal dialogs for Settings Backup & Sync:
 * - Connection configuration (WebDAV / GitHub Secret Gist)
 * - Unified Merge Check (two-column plaintext Git diff + 4-option master preset + per-item radio choices)
 * - Delete Cloud Backup confirmation (alertdialog requiring "DELETE")
 */

import "./i18nCatalog.js";
import { uiT } from "./i18n.js";
import { createModalCloseButton, openModal } from "./modal.js";
import type {
  CommitPreviewReply,
  ConnectionTestReply,
  MergeDiffItem,
  SettingsSyncClient,
  SettingsSyncStatus,
  SyncBackendId,
  SyncPreviewReply,
} from "./settingsSyncTypes.js";

/** Maps well-known settings.json keys to their localized label key in i18nCatalog. */
const KNOWN_SETTING_LABEL_KEYS: Readonly<Record<string, string>> = {
  language: "ui.views.sidebar.language",
  "appearance.theme": "ui.vbide.settings.theme.label",
  "editor.blockLayout": "ui.vbide.settings.blockLayout.label",
  "editor.continueCommentOnNewline": "ui.vbide.settings.continueComment.label",
  "editor.mirrorCommentSpacing": "ui.vbide.settings.mirrorComment.label",
  "editor.insertOptionExplicit": "ui.vbide.settings.optionExplicit.label",
  "editor.codeLens": "ui.vbide.settings.codeLens.label",
  "editor.vimMode": "ui.vbide.settings.vimMode.label",
  "editor.minimap": "ui.vbide.settings.minimap.label",
  "editor.fontFamily": "ui.vbide.settings.fontFamily.label",
  "editor.indentGuideStyle": "ui.vbide.settings.indentGuides.label",
  "editor.zoom": "ui.vbide.settings.zoom.label",
  "ui.fontSize": "ui.vbide.settings.uiFontSize.label",
  "ui.toolPaneFontSize": "ui.vbide.settings.toolPaneFontSize.label",
  "explorer.treeFollowsEditor": "ui.vbide.settings.treeFollows.label",
  "explorer.view": "ui.vbide.settings.explorerView.label",
  "explorer.sort": "ui.vbide.settings.explorerSort.label",
  "explorer.hideProblemBadges": "ui.vbide.settings.hideExplorerBadges.label",
  "editor.hideTabProblemBadges": "ui.vbide.settings.hideTabBadges.label",
  "ui.hiddenPaneBadges": "ui.vbide.settings.hiddenPaneBadges.label",
  "immediate.freeEditMode": "ui.vbide.settings.freeEdit.label",
  "smartEnter.omitNextVariable": "ui.vbide.settings.omitNextVar.label",
  "smartEnter.autoOnErrorGoto0": "ui.vbide.settings.autoGoto0.label",
  "format.autoAlignAsKeywords": "ui.vbide.settings.alignAs.label",
  "format.indentSize": "ui.vbide.settings.indentSize.label",
  "editor.declareVariablePosition": "ui.vbide.settings.declarePosition.label",
  "explorer.personalWorkbookMode": "ui.vbide.settings.personalMode.label",
  "explorer.folderAutoCollapse": "ui.vbide.settings.folderCollapse.label",
  "debug.callStackMode": "ui.vbide.settings.callStackMode.label",
  "outline.autoExpand": "ui.vbide.settings.outlineExpand.label",
  "attributes.applyOnSave": "ui.vbide.settings.applyAttributes.label",
  "designer.snap": "ui.vbide.settings.designerSnap.label",
  "designer.gridSize": "ui.vbide.settings.designerGrid.label",
  "update.checkOnStart": "ui.vbide.settings.updateCheck.label",
  "toolbar.pinnedCommands": "ui.vbide.settings.backup.scope.toolbar",
};

const MERGE_KIND_LABEL_KEYS: Readonly<Record<MergeDiffItem["kind"], string>> = {
  conflict: "ui.vbide.settings.backup.merge.kind.conflict",
  added: "ui.vbide.settings.backup.merge.kind.added",
  localOnly: "ui.vbide.settings.backup.merge.kind.localOnly",
  modified: "ui.vbide.settings.backup.merge.kind.modified",
};
export function resolveMergeItemLabel(item: MergeDiffItem): string {
  const directKey = KNOWN_SETTING_LABEL_KEYS[item.path];
  if (directKey) {
    return uiT(directKey);
  }
  if (item.group === "appearance.customThemes" && item.entryName) {
    return uiT("ui.vbide.settings.backup.merge.entryLabel", {
      group: uiT("ui.vbide.settings.backup.scope.themes"),
      name: item.entryName,
    });
  }
  if (item.group === "editor.keybindings" && item.entryName) {
    return uiT("ui.vbide.settings.backup.merge.entryLabel", {
      group: uiT("ui.vbide.settings.backup.scope.keys"),
      name: item.entryName,
    });
  }
  if (item.group === "analysis.ruleSeverityOverrides" && item.entryName) {
    return uiT("ui.vbide.settings.backup.merge.entryLabel", {
      group: uiT("ui.vbide.settings.backup.scope.rules"),
      name: item.entryName,
    });
  }
  if (item.group === "snippets" && item.entryName) {
    return uiT("ui.vbide.settings.backup.merge.entryLabel", {
      group: uiT("ui.vbide.settings.backup.scope.snippets"),
      name: item.entryName,
    });
  }
  if (item.group === "paneLayout") {
    return uiT("ui.vbide.settings.backup.scope.layout");
  }
  return item.path;
}

/** Opens the WebDAV or GitHub Secret Gist connection modal. */
export function openConnectionDialog(
  backend: SyncBackendId,
  status: SettingsSyncStatus,
  client: SettingsSyncClient,
  onUpdated: (next: SettingsSyncStatus) => void,
): void {
  const isWebDav = backend === "webdav";
  const titleText = uiT(
    isWebDav
      ? "ui.vbide.settings.backup.connection.titleWebdav"
      : "ui.vbide.settings.backup.connection.titleGist",
  );

  let busy = false;
  const { card, dismiss } = openModal({
    backdropId: "sbs-connection-backdrop",
    cardId: "sbs-connection-card",
    label: titleText,
    beforeDismiss: () => !busy,
  });

  const head = document.createElement("div");
  head.className = "modal-head";
  const title = document.createElement("span");
  title.className = "modal-title";
  title.textContent = titleText;
  const closeBtn = createModalCloseButton({ id: "sbs-connection-close", onClose: dismiss });
  head.append(title, closeBtn);

  const form = document.createElement("div");
  form.className = "sbs-panel";

  let urlInput: HTMLInputElement | null = null;
  let userInput: HTMLInputElement | null = null;
  let passwordInput: HTMLInputElement | null = null;
  let insecureRow: HTMLLabelElement | null = null;
  let insecureCheckbox: HTMLInputElement | null = null;
  let tokenInput: HTMLInputElement | null = null;
  let gistIdInput: HTMLInputElement | null = null;

  if (isWebDav) {
    urlInput = addField(
      form,
      "sbs-webdav-url",
      uiT("ui.vbide.settings.backup.connection.url"),
      "url",
      status.webdav.url,
    );
    userInput = addField(
      form,
      "sbs-webdav-user",
      uiT("ui.vbide.settings.backup.connection.username"),
      "text",
      status.webdav.username,
    );
    passwordInput = addField(
      form,
      "sbs-webdav-password",
      uiT("ui.vbide.settings.backup.connection.appPassword"),
      "password",
      "",
      status.webdav.configured
        ? uiT("ui.vbide.settings.backup.connection.savedPlaceholder")
        : "",
    );

    insecureRow = document.createElement("label");
    insecureRow.className = "sbs-row";
    insecureCheckbox = document.createElement("input");
    insecureCheckbox.id = "sbs-webdav-insecure";
    insecureCheckbox.type = "checkbox";
    insecureCheckbox.checked = status.webdav.allowInsecureHttp;
    const insecureText = document.createElement("span");
    insecureText.textContent = uiT("ui.vbide.settings.backup.connection.allowInsecureHttp");
    insecureRow.append(insecureCheckbox, insecureText);
    const updateInsecureVisibility = (): void => {
      if (!insecureRow || !urlInput) return;
      insecureRow.hidden = !urlInput.value.trim().toLowerCase().startsWith("http://");
    };
    urlInput.addEventListener("input", updateInsecureVisibility);
    updateInsecureVisibility();
    form.appendChild(insecureRow);
  } else {
    tokenInput = addField(
      form,
      "sbs-gist-token",
      uiT("ui.vbide.settings.backup.connection.githubToken"),
      "password",
      "",
      status.gist.configured
        ? uiT("ui.vbide.settings.backup.connection.savedPlaceholder")
        : "",
    );
    gistIdInput = addField(
      form,
      "sbs-gist-id",
      uiT("ui.vbide.settings.backup.connection.gistId"),
      "text",
      status.gist.gistId,
      uiT("ui.vbide.settings.backup.connection.gistPlaceholder"),
    );
  }

  const warning = document.createElement("div");
  warning.className = "sbs-alert";
  warning.setAttribute("role", "note");
  warning.textContent = uiT("ui.vbide.settings.backup.connection.warning");
  form.appendChild(warning);

  const resultBox = document.createElement("div");
  resultBox.id = "sbs-connection-result";
  resultBox.className = "sbs-banner";
  resultBox.setAttribute("role", "status");
  resultBox.hidden = true;
  form.appendChild(resultBox);

  const footer = document.createElement("div");
  footer.className = "modal-buttons";

  const clearBtn = document.createElement("button");
  clearBtn.id = "sbs-connection-clear";
  clearBtn.type = "button";
  clearBtn.className = "modal-button";
  clearBtn.textContent = uiT("ui.vbide.settings.backup.connection.clear");
  clearBtn.disabled = isWebDav ? !status.webdav.configured : !status.gist.configured;

  const testBtn = document.createElement("button");
  testBtn.id = "sbs-connection-test";
  testBtn.type = "button";
  testBtn.className = "modal-button";
  testBtn.textContent = uiT("ui.vbide.settings.backup.connection.test");

  const saveBtn = document.createElement("button");
  saveBtn.id = "sbs-connection-save";
  saveBtn.type = "button";
  saveBtn.className = "modal-button primary";
  saveBtn.textContent = uiT("ui.vbide.settings.backup.connection.save");

  footer.append(clearBtn, testBtn, saveBtn);
  card.append(head, form, footer);

  const setBusy = (nextBusy: boolean): void => {
    busy = nextBusy;
    clearBtn.disabled = nextBusy || (isWebDav ? !status.webdav.configured : !status.gist.configured);
    testBtn.disabled = nextBusy;
    saveBtn.disabled = nextBusy;
    closeBtn.disabled = nextBusy;
  };

  const showResult = (text: string, tone: "good" | "error" | "warning" | "muted"): void => {
    resultBox.hidden = false;
    resultBox.dataset.tone = tone;
    resultBox.textContent = text;
  };

  const runAction = async (save: boolean): Promise<void> => {
    const payload = isWebDav
      ? {
          backend: "webdav",
          url: urlInput?.value.trim() ?? "",
          username: userInput?.value.trim() ?? "",
          password: passwordInput?.value ?? "",
          allowInsecureHttp: insecureCheckbox?.checked ?? false,
        }
      : {
          backend: "gist",
          token: tokenInput?.value.trim() ?? "",
          gistId: gistIdInput?.value.trim() ?? "",
        };

    setBusy(true);
    showResult(uiT("ui.vbide.settings.backup.connection.testing"), "muted");
    try {
      const reply = (await client.request(
        save ? "saveConnection" : "testConnection",
        {},
        JSON.stringify(payload),
      )) as unknown as ConnectionTestReply;

      if (!reply.ok) {
        showResult(
          reply.message || uiT("ui.vbide.settings.backup.connection.failed"),
          "error",
        );
        return;
      }

      if (reply.status) {
        onUpdated(reply.status);
      }

      if (save) {
        dismiss();
      } else {
        const msg = reply.scopeWarning
          ? `${uiT("ui.vbide.settings.backup.connection.success")} ${reply.scopeWarning}`
          : uiT("ui.vbide.settings.backup.connection.success");
        showResult(msg, reply.scopeWarning ? "warning" : "good");
      }
    } finally {
      setBusy(false);
    }
  };

  testBtn.addEventListener("click", () => {
    void runAction(false);
  });
  saveBtn.addEventListener("click", () => {
    void runAction(true);
  });
  clearBtn.addEventListener("click", () => {
    void (async () => {
      setBusy(true);
      try {
        const reply = (await client.request("clearConnection", { backend })) as unknown as SettingsSyncStatus;
        if (reply.ok) {
          onUpdated(reply);
          dismiss();
        }
      } finally {
        setBusy(false);
      }
    })();
  });

  (urlInput ?? tokenInput)?.focus();
}

/** Opens the unified Merge Check modal for both local JSON imports and cloud syncs. */
export function openMergeCheckDialog(
  preview: SyncPreviewReply,
  client: SettingsSyncClient,
  onCommitted: (reply: CommitPreviewReply) => void,
): void {
  const diff = preview.diff;
  if (!diff || !preview.previewId) {
    return;
  }

  const isLocalImport = preview.sourceKind === "local";
  let busy = false;
  let preset: "cloud" | "local" | "smart" | "custom" = "smart";
  const choices = new Map<string, "local" | "cloud">();

  const applySmartDefaults = (): void => {
    choices.clear();
    for (const item of diff.items) {
      if (item.recommended === "local" || item.recommended === "cloud") {
        choices.set(item.id, item.recommended);
      }
    }
  };
  applySmartDefaults();

  const { card, dismiss } = openModal({
    backdropId: "sbs-merge-backdrop",
    cardId: "sbs-merge-card",
    label: uiT("ui.vbide.settings.backup.merge.title"),
    beforeDismiss: () => !busy,
    closed: () => {
      void client.request("cancelPreview");
    },
  });

  const head = document.createElement("div");
  head.className = "modal-head";
  const title = document.createElement("span");
  title.className = "modal-title";
  title.textContent = uiT("ui.vbide.settings.backup.merge.title");
  const countEl = document.createElement("span");
  countEl.id = "sbs-merge-count";
  countEl.className = "sbs-chip";
  const closeBtn = createModalCloseButton({ id: "sbs-merge-close", onClose: dismiss });
  head.append(title, countEl, closeBtn);

  const rightColLabel = uiT(
    isLocalImport
      ? "ui.vbide.settings.backup.merge.imported"
      : "ui.vbide.settings.backup.merge.cloud",
  );
  const leftColLabel = uiT("ui.vbide.settings.backup.merge.local");

  const diffHead = document.createElement("div");
  diffHead.className = "sbs-row";
  const leftHead = document.createElement("span");
  leftHead.className = "sbs-title";
  leftHead.textContent = leftColLabel;
  const rightHead = document.createElement("span");
  rightHead.className = "sbs-title";
  rightHead.textContent = rightColLabel;
  diffHead.append(leftHead, rightHead);

  const diffBox = document.createElement("div");
  diffBox.id = "sbs-merge-diff";
  diffBox.className = "sbs-merge-diff";
  diffBox.tabIndex = 0;

  const presetsBar = document.createElement("div");
  presetsBar.className = "sbs-presets";
  presetsBar.setAttribute("role", "group");
  presetsBar.setAttribute("aria-label", uiT("ui.vbide.settings.backup.merge.title"));

  const presetButtons: Record<"cloud" | "local" | "smart" | "custom", HTMLButtonElement> = {
    cloud: makePresetButton(
      "cloud",
      uiT(
        isLocalImport
          ? "ui.vbide.settings.backup.merge.applyImport"
          : "ui.vbide.settings.backup.merge.restoreCloud",
      ),
    ),
    local: makePresetButton(
      "local",
      uiT(
        isLocalImport
          ? "ui.vbide.settings.backup.merge.keepLocal"
          : "ui.vbide.settings.backup.merge.saveLocal",
      ),
    ),
    smart: makePresetButton("smart", uiT("ui.vbide.settings.backup.merge.smart")),
    custom: makePresetButton("custom", uiT("ui.vbide.settings.backup.merge.custom")),
  };
  presetsBar.append(
    presetButtons.cloud,
    presetButtons.local,
    presetButtons.smart,
    presetButtons.custom,
  );

  const itemsHost = document.createElement("div");
  itemsHost.id = "sbs-merge-items";
  itemsHost.className = "sbs-merge-items";

  const errorBox = document.createElement("div");
  errorBox.className = "sbs-alert";
  errorBox.setAttribute("role", "alert");
  errorBox.hidden = true;

  const footer = document.createElement("div");
  footer.className = "modal-buttons";
  const statusEl = document.createElement("span");
  statusEl.id = "sbs-merge-status";
  statusEl.className = "sbs-chip";
  statusEl.setAttribute("role", "status");
  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.className = "modal-button";
  cancelBtn.textContent = uiT("ui.vbide.confirm.cancel");
  cancelBtn.addEventListener("click", dismiss);

  const applyBtn = document.createElement("button");
  applyBtn.id = "sbs-merge-apply";
  applyBtn.type = "button";
  applyBtn.className = "modal-button primary";
  applyBtn.textContent = uiT("ui.vbide.settings.backup.merge.apply");

  footer.append(statusEl, cancelBtn, applyBtn);
  card.append(head, diffHead, diffBox, presetsBar, itemsHost, errorBox, footer);

  const unresolvedCount = (): number =>
    diff.items.filter((item) => !choices.has(item.id)).length;

  const renderAll = (): void => {
    const unresolved = unresolvedCount();
    countEl.textContent = uiT("ui.vbide.settings.backup.merge.count", {
      differences: String(diff.items.length),
      conflicts: String(unresolved),
    });

    for (const [key, btn] of Object.entries(presetButtons)) {
      const active = key === preset;
      btn.classList.toggle("active", active);
      btn.setAttribute("aria-pressed", String(active));
      btn.disabled = busy || diff.isNoOp;
    }

    const oldDiffScroll = diffBox.scrollTop;
    diffBox.replaceChildren();
    if (diff.isNoOp) {
      const empty = document.createElement("div");
      empty.className = "sbs-banner";
      empty.textContent = uiT("ui.vbide.settings.backup.merge.noDifferences");
      diffBox.appendChild(empty);
    } else {
      for (const row of diff.rows) {
        const rowEl = document.createElement("div");
        rowEl.className = "sync-diff-row";
        rowEl.dataset.kind = row.kind;
        if (row.itemId && !choices.has(row.itemId)) {
          rowEl.classList.add("unresolved");
        }

        const chosenSide = row.itemId ? choices.get(row.itemId) : undefined;
        appendCell(rowEl, row.localLine, row.localText, chosenSide === "local");
        appendCell(rowEl, row.remoteLine, row.remoteText, chosenSide === "cloud");
        diffBox.appendChild(rowEl);
      }
    }
    diffBox.scrollTop = oldDiffScroll;

    const oldItemsScroll = itemsHost.scrollTop;
    itemsHost.replaceChildren();
    for (const item of diff.items) {
      const chosen = choices.get(item.id);
      const row = document.createElement("div");
      row.className = "sbs-merge-item" + (chosen ? "" : " unresolved");
      row.dataset.mergeItem = item.id;

      const copy = document.createElement("div");
      copy.className = "sbs-row";

      const textWrap = document.createElement("div");
      textWrap.className = "sbs-panel";
      const labelEl = document.createElement("span");
      labelEl.className = "sbs-title";
      labelEl.textContent = resolveMergeItemLabel(item);
      const pathEl = document.createElement("code");
      pathEl.className = "sbs-meta";
      pathEl.textContent = item.path;
      textWrap.append(labelEl, pathEl);

      const kindPill = document.createElement("span");
      kindPill.className = "sbs-chip";
      kindPill.dataset.tone =
        item.kind === "conflict" ? "error" : item.kind === "added" ? "good" : "warning";
      kindPill.textContent = uiT(MERGE_KIND_LABEL_KEYS[item.kind]);

      copy.append(textWrap, kindPill);

      const choiceGroup = document.createElement("div");
      choiceGroup.className = "sbs-row";
      choiceGroup.setAttribute("role", "radiogroup");
      choiceGroup.setAttribute("aria-label", `${labelEl.textContent} (${item.path})`);

      choiceGroup.append(
        makeRadio(item.id, "local", leftColLabel, chosen === "local", () => {
          choices.set(item.id, "local");
          preset = "custom";
          renderAll();
        }),
        makeRadio(item.id, "cloud", rightColLabel, chosen === "cloud", () => {
          choices.set(item.id, "cloud");
          preset = "custom";
          renderAll();
        }),
      );

      row.append(copy, choiceGroup);
      itemsHost.appendChild(row);
    }
    itemsHost.scrollTop = oldItemsScroll;

    if (diff.isNoOp) {
      statusEl.dataset.tone = "good";
      statusEl.textContent = uiT("ui.vbide.settings.backup.merge.noDifferences");
      applyBtn.disabled = true;
    } else if (unresolved > 0) {
      statusEl.dataset.tone = "error";
      statusEl.textContent = uiT("ui.vbide.settings.backup.merge.unresolved", {
        count: String(unresolved),
      });
      applyBtn.disabled = true;
    } else {
      statusEl.dataset.tone = "good";
      statusEl.textContent = uiT("ui.vbide.settings.backup.merge.ready");
      applyBtn.disabled = busy;
    }
  };

  for (const mode of ["cloud", "local", "smart", "custom"] as const) {
    presetButtons[mode].addEventListener("click", () => {
      preset = mode;
      if (mode === "cloud" || mode === "local") {
        for (const item of diff.items) {
          choices.set(item.id, mode);
        }
      } else if (mode === "smart") {
        applySmartDefaults();
      }
      renderAll();
    });
  }

  applyBtn.addEventListener("click", () => {
    if (unresolvedCount() > 0 || busy) {
      return;
    }
    void (async () => {
      busy = true;
      errorBox.hidden = true;
      renderAll();
      try {
        const choiceRecord: Record<string, string> = {};
        for (const [k, v] of choices) {
          choiceRecord[k] = v;
        }
        const reply = (await client.request(
          "commitPreview",
          {},
          JSON.stringify({
            previewId: preview.previewId,
            sourceKind: preview.sourceKind ?? "cloud",
            direction: preset,
            choices: choiceRecord,
          }),
        )) as unknown as CommitPreviewReply;

        if (!reply.ok) {
          errorBox.hidden = false;
          errorBox.textContent = reply.message || uiT("ui.vbide.settings.backup.merge.applyFailed");
          return;
        }

        busy = false;
        onCommitted(reply);
        dismiss();
      } finally {
        busy = false;
        if (card.isConnected) {
          renderAll();
        }
      }
    })();
  });

  renderAll();
  presetButtons.smart.focus();
}

/** Opens the Delete Cloud Backup alertdialog requiring the user to type DELETE. */
export function openDeleteCloudDialog(
  backend: SyncBackendId,
  client: SettingsSyncClient,
  onDeleted: (next: SettingsSyncStatus) => void,
): void {
  const backendLabel =
    backend === "webdav"
      ? uiT("ui.vbide.settings.backup.cloud.webdav")
      : uiT("ui.vbide.settings.backup.cloud.gist");

  let busy = false;
  const { card, dismiss } = openModal({
    backdropId: "sbs-delete-backdrop",
    cardId: "sbs-delete-card",
    label: uiT("ui.vbide.settings.backup.delete.title"),
    role: "alertdialog",
    beforeDismiss: () => !busy,
  });

  const title = document.createElement("div");
  title.className = "modal-title";
  title.textContent = uiT("ui.vbide.settings.backup.delete.title");

  const detail = document.createElement("p");
  detail.className = "modal-detail";
  detail.textContent = uiT("ui.vbide.settings.backup.delete.detail", { backend: backendLabel });

  const input = addField(
    card,
    "sbs-delete-phrase",
    uiT("ui.vbide.settings.backup.delete.instruction"),
    "text",
    "",
    "DELETE",
  );

  const errorBox = document.createElement("div");
  errorBox.className = "sbs-alert";
  errorBox.setAttribute("role", "alert");
  errorBox.hidden = true;

  const footer = document.createElement("div");
  footer.className = "modal-buttons";
  const cancelBtn = document.createElement("button");
  cancelBtn.type = "button";
  cancelBtn.className = "modal-button";
  cancelBtn.textContent = uiT("ui.vbide.confirm.cancel");
  cancelBtn.addEventListener("click", dismiss);

  const confirmBtn = document.createElement("button");
  confirmBtn.id = "sbs-delete-confirm";
  confirmBtn.type = "button";
  confirmBtn.className = "modal-button danger";
  confirmBtn.textContent = uiT("ui.vbide.settings.backup.delete.confirm");
  confirmBtn.disabled = true;

  footer.append(cancelBtn, confirmBtn);
  card.prepend(title, detail);
  card.append(errorBox, footer);

  input.addEventListener("input", () => {
    confirmBtn.disabled = busy || input.value !== "DELETE";
  });

  confirmBtn.addEventListener("click", () => {
    if (input.value !== "DELETE" || busy) return;
    void (async () => {
      busy = true;
      confirmBtn.disabled = true;
      cancelBtn.disabled = true;
      errorBox.hidden = true;
      try {
        const reply = (await client.request(
          "deleteCloud",
          {},
          JSON.stringify({ phrase: input.value }),
        )) as unknown as SettingsSyncStatus;
        if (!reply.ok) {
          errorBox.hidden = false;
          errorBox.textContent = reply.message || uiT("ui.vbide.settings.backup.delete.failed");
          return;
        }
        busy = false;
        onDeleted(reply);
        dismiss();
      } finally {
        busy = false;
        cancelBtn.disabled = false;
        confirmBtn.disabled = input.value !== "DELETE";
      }
    })();
  });

  input.focus();
}

function addField(
  parent: HTMLElement,
  id: string,
  labelText: string,
  type: string,
  initialValue: string,
  placeholder = "",
): HTMLInputElement {
  const wrap = document.createElement("label");
  wrap.className = "designer-rename-field";
  const lbl = document.createElement("span");
  lbl.textContent = labelText;
  const input = document.createElement("input");
  input.id = id;
  input.type = type;
  input.className = "modal-text-input";
  input.value = initialValue;
  if (placeholder) {
    input.placeholder = placeholder;
  }
  wrap.append(lbl, input);
  parent.appendChild(wrap);
  return input;
}

function makePresetButton(mode: string, label: string): HTMLButtonElement {
  const btn = document.createElement("button");
  btn.type = "button";
  btn.className = "sbs-card-btn";
  btn.dataset.preset = mode;
  btn.textContent = label;
  return btn;
}

function appendCell(
  rowEl: HTMLElement,
  lineNumber: number | null,
  text: string,
  applied: boolean,
): void {
  const gutter = document.createElement("span");
  gutter.className = "sync-gutter";
  gutter.textContent = lineNumber !== null ? String(lineNumber) : "";
  const code = document.createElement("span");
  code.className = "sync-code" + (applied ? " is-applied" : "");
  code.textContent = applied ? `${text} ✓` : text;
  rowEl.append(gutter, code);
}

function makeRadio(
  itemId: string,
  value: "local" | "cloud",
  labelText: string,
  checked: boolean,
  onChange: () => void,
): HTMLLabelElement {
  const label = document.createElement("label");
  const input = document.createElement("input");
  input.type = "radio";
  input.name = `sbs-merge-${itemId}`;
  input.value = value;
  input.checked = checked;
  input.addEventListener("change", onChange);
  const span = document.createElement("span");
  span.textContent = labelText;
  label.append(input, span);
  return label;
}
