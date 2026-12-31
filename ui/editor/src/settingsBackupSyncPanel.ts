/**
 * "Backup & Sync" category panel mounted inside the Settings modal.
 * Strictly follows the approved UI design: Sync Scope, Local Backup & Restore,
 * and Cloud Sync (WebDAV / GitHub Secret Gist, binary Configure Encryption, Session Auto-Sync).
 */

import "./i18nCatalog.js";
import { uiT } from "./i18n.js";
import {
  openConnectionDialog,
  openDeleteCloudDialog,
  openMergeCheckDialog,
} from "./settingsSyncDialogs.js";
import type {
  SettingsSyncClient,
  SettingsSyncScope,
  SettingsSyncStatus,
  SyncBackendId,
  SyncPreviewReply,
} from "./settingsSyncTypes.js";

export interface BackupSyncPanelHandle {
  element: HTMLElement;
  searchText(): string;
  refresh(): void;
  updateCopy(): void;
}

const DEFAULT_STATUS: SettingsSyncStatus = {
  ok: true,
  activeBackend: "webdav",
  scope: {
    customThemes: true,
    keybindings: true,
    toolbar: true,
    ruleOverrides: false,
    snippets: true,
    paneLayout: false,
  },
  encryptionEnabled: false,
  hasPassphrase: false,
  autoSyncEnabled: false,
  autoSyncIntervalMinutes: 60,
  webdav: {
    configured: false,
    url: "",
    username: "",
    allowInsecureHttp: false,
    lastSyncedAt: null,
    cloudExists: false,
    status: "idle",
    lastError: null,
    remoteCommitPendingLocalSync: false,
  },
  gist: {
    configured: false,
    gistId: "",
    lastSyncedAt: null,
    cloudExists: false,
    status: "idle",
    lastError: null,
    scopeWarning: null,
    remoteCommitPendingLocalSync: false,
  },
};

export function createSettingsBackupSyncPanel(client: SettingsSyncClient): BackupSyncPanelHandle {
  let state: SettingsSyncStatus = structuredClone(DEFAULT_STATUS);
  let busy = false;

  const root = document.createElement("div");
  root.id = "sbs-panel";
  root.className = "sbs-panel";

  // --- Section 1: Sync Scope ---
  const scopeSection = document.createElement("section");
  scopeSection.className = "sbs-section";
  const scopeHead = document.createElement("div");
  scopeHead.className = "sbs-row";
  const scopeTitle = document.createElement("h3");
  scopeTitle.className = "sbs-title";
  scopeHead.appendChild(scopeTitle);

  const scopeGrid = document.createElement("div");
  scopeGrid.className = "sbs-grid2";

  const scopeItems: {
    key: keyof SettingsSyncScope | "core";
    labelKey: string;
    code: string;
    checkbox: HTMLInputElement;
    labelEl: HTMLSpanElement;
  }[] = [];

  const scopeDefs: { key: keyof SettingsSyncScope | "core"; labelKey: string; code: string }[] = [
    { key: "core", labelKey: "ui.vbide.settings.backup.scope.core", code: "" },
    {
      key: "customThemes",
      labelKey: "ui.vbide.settings.backup.scope.themes",
      code: "customThemes",
    },
    { key: "keybindings", labelKey: "ui.vbide.settings.backup.scope.keys", code: "keybindings" },
    { key: "toolbar", labelKey: "ui.vbide.settings.backup.scope.toolbar", code: "toolbar" },
    {
      key: "ruleOverrides",
      labelKey: "ui.vbide.settings.backup.scope.rules",
      code: "ruleOverrides",
    },
    { key: "snippets", labelKey: "ui.vbide.settings.backup.scope.snippets", code: "snippets" },
    { key: "paneLayout", labelKey: "ui.vbide.settings.backup.scope.layout", code: "paneLayout" },
  ];

  for (const def of scopeDefs) {
    const label = document.createElement("label");
    label.className = "settings-pane-badge-item";
    const cb = document.createElement("input");
    cb.type = "checkbox";
    cb.dataset.scopeKey = def.key;
    if (def.key === "core") {
      cb.checked = true;
      cb.disabled = true;
    } else {
      cb.addEventListener("change", () => {
        const nextScope: SettingsSyncScope = { ...state.scope, [def.key]: cb.checked };
        state = { ...state, scope: nextScope };
        void syncRequest("setScope", {}, JSON.stringify(nextScope));
      });
    }
    const nameSpan = document.createElement("span");
    nameSpan.className = "settings-pane-badge-name";
    label.append(cb, nameSpan);
    if (def.code) {
      const codeEl = document.createElement("code");
      codeEl.className = "sbs-meta";
      codeEl.textContent = def.code;
      label.appendChild(codeEl);
    }
    scopeGrid.appendChild(label);
    scopeItems.push({ ...def, checkbox: cb, labelEl: nameSpan });
  }
  scopeSection.append(scopeHead, scopeGrid);

  // --- Section 2: Local Backup & Restore ---
  const localSection = document.createElement("section");
  localSection.className = "sbs-section";
  const localHead = document.createElement("div");
  localHead.className = "sbs-row";
  const localTitle = document.createElement("h3");
  localTitle.className = "sbs-title";
  localHead.appendChild(localTitle);

  const localActions = document.createElement("div");
  localActions.className = "modal-buttons";
  const exportBtn = makeIconButton("sbs-export-json", "codicon-cloud-download");
  const importBtn = makeIconButton("sbs-import-json", "codicon-cloud-upload");
  localActions.append(exportBtn.btn, importBtn.btn);

  const pasteDetails = document.createElement("details");
  const pasteSummary = document.createElement("summary");
  const pasteArea = document.createElement("textarea");
  pasteArea.id = "sbs-paste-json";
  pasteArea.className = "sbs-paste";
  pasteArea.rows = 4;
  pasteArea.spellcheck = false;
  const pasteActions = document.createElement("div");
  pasteActions.className = "modal-buttons";
  const importPastedBtn = document.createElement("button");
  importPastedBtn.id = "sbs-import-pasted";
  importPastedBtn.type = "button";
  importPastedBtn.className = "modal-button";
  pasteActions.appendChild(importPastedBtn);
  pasteDetails.append(pasteSummary, pasteArea, pasteActions);

  const localResult = document.createElement("div");
  localResult.id = "sbs-local-result";
  localResult.className = "sbs-banner";
  localResult.setAttribute("role", "status");
  localResult.hidden = true;

  localSection.append(localHead, localActions, pasteDetails, localResult);

  // --- Section 3: Cloud Sync ---
  const cloudSection = document.createElement("section");
  cloudSection.className = "sbs-section";
  const cloudHead = document.createElement("div");
  cloudHead.className = "sbs-row";
  const cloudTitle = document.createElement("h3");
  cloudTitle.className = "sbs-title";
  const cloudChip = document.createElement("span");
  cloudChip.id = "sbs-cloud-chip";
  cloudChip.className = "sbs-chip";
  cloudHead.append(cloudTitle, cloudChip);

  const backendGrid = document.createElement("div");
  backendGrid.className = "sbs-grid2";
  backendGrid.setAttribute("role", "radiogroup");

  const webdavCard = makeBackendCard("webdav");
  const gistCard = makeBackendCard("gist");
  backendGrid.append(webdavCard.btn, gistCard.btn);

  const banner = document.createElement("div");
  banner.id = "sbs-sync-banner";
  banner.className = "sbs-banner";
  const bannerCopy = document.createElement("div");
  bannerCopy.className = "sbs-panel";
  const bannerStatus = document.createElement("span");
  bannerStatus.id = "sbs-sync-status";
  bannerStatus.className = "sbs-title";
  const bannerMeta = document.createElement("span");
  bannerMeta.id = "sbs-sync-meta";
  bannerMeta.className = "sbs-meta";
  bannerCopy.append(bannerStatus, bannerMeta);

  const bannerActions = document.createElement("div");
  bannerActions.className = "sbs-row";
  const syncNowBtn = makeIconButton("sbs-sync-now", "codicon-sync");
  const connectBtn = document.createElement("button");
  connectBtn.id = "sbs-connect-btn";
  connectBtn.type = "button";
  connectBtn.className = "modal-button";
  const deleteCloudBtn = document.createElement("button");
  deleteCloudBtn.id = "sbs-delete-cloud";
  deleteCloudBtn.type = "button";
  deleteCloudBtn.className = "modal-button danger";
  bannerActions.append(syncNowBtn.btn, connectBtn, deleteCloudBtn);
  banner.append(bannerCopy, bannerActions);

  // Configure Encryption (binary Plain / Encrypted)
  const encLine = document.createElement("div");
  encLine.className = "sbs-row";
  const encCopy = document.createElement("div");
  encCopy.className = "sbs-panel";
  const encTitle = document.createElement("strong");
  encTitle.className = "sbs-title";
  const encState = document.createElement("span");
  encState.id = "sbs-encryption-state";
  encState.className = "sbs-meta";
  encCopy.append(encTitle, encState);

  const encSeg = document.createElement("div");
  encSeg.className = "sbs-row";
  encSeg.setAttribute("role", "radiogroup");
  const plainBtn = document.createElement("button");
  plainBtn.id = "sbs-enc-plain";
  plainBtn.type = "button";
  plainBtn.className = "sbs-card-btn";
  plainBtn.setAttribute("role", "radio");
  const encryptedBtn = document.createElement("button");
  encryptedBtn.id = "sbs-enc-encrypted";
  encryptedBtn.type = "button";
  encryptedBtn.className = "sbs-card-btn";
  encryptedBtn.setAttribute("role", "radio");
  const changePassBtn = document.createElement("button");
  changePassBtn.id = "sbs-change-passphrase";
  changePassBtn.type = "button";
  changePassBtn.className = "modal-button";
  encSeg.append(plainBtn, encryptedBtn, changePassBtn);
  encLine.append(encCopy, encSeg);

  const passBox = document.createElement("div");
  passBox.id = "sbs-passphrase-box";
  passBox.className = "sbs-passbox";
  passBox.hidden = true;

  const passField1 = document.createElement("label");
  passField1.className = "designer-rename-field";
  const passLbl1 = document.createElement("span");
  const passInput1 = document.createElement("input");
  passInput1.id = "sbs-passphrase";
  passInput1.type = "password";
  passInput1.className = "modal-text-input";
  passField1.append(passLbl1, passInput1);

  const passField2 = document.createElement("label");
  passField2.className = "designer-rename-field";
  const passLbl2 = document.createElement("span");
  const passInput2 = document.createElement("input");
  passInput2.id = "sbs-passphrase-confirm";
  passInput2.type = "password";
  passInput2.className = "modal-text-input";
  passField2.append(passLbl2, passInput2);

  const savePassBtn = document.createElement("button");
  savePassBtn.id = "sbs-save-passphrase";
  savePassBtn.type = "button";
  savePassBtn.className = "modal-button primary";

  const passWarning = document.createElement("div");
  passWarning.className = "sbs-alert";
  passWarning.setAttribute("role", "note");

  const passError = document.createElement("div");
  passError.id = "sbs-passphrase-error";
  passError.className = "sbs-alert";
  passError.setAttribute("role", "alert");
  passError.hidden = true;

  passBox.append(passField1, passField2, savePassBtn, passWarning, passError);

  // Automatic sync during this session
  const autoLine = document.createElement("div");
  autoLine.className = "sbs-row";
  const autoToggleWrap = document.createElement("label");
  autoToggleWrap.className = "sbs-row";
  const autoCheckbox = document.createElement("input");
  autoCheckbox.id = "sbs-auto-sync";
  autoCheckbox.type = "checkbox";
  const autoLabel = document.createElement("span");
  autoToggleWrap.append(autoCheckbox, autoLabel);

  const periodSelect = document.createElement("select");
  periodSelect.id = "sbs-sync-period";
  const periodOptions: { value: number; key: string; el: HTMLOptionElement }[] = [
    { value: 30, key: "ui.vbide.settings.backup.auto.30m", el: document.createElement("option") },
    { value: 60, key: "ui.vbide.settings.backup.auto.1h", el: document.createElement("option") },
    { value: 360, key: "ui.vbide.settings.backup.auto.6h", el: document.createElement("option") },
    { value: 1440, key: "ui.vbide.settings.backup.auto.24h", el: document.createElement("option") },
  ];
  for (const opt of periodOptions) {
    opt.el.value = String(opt.value);
    periodSelect.appendChild(opt.el);
  }

  const autoRunNowBtn = document.createElement("button");
  autoRunNowBtn.id = "sbs-auto-sync-now";
  autoRunNowBtn.type = "button";
  autoRunNowBtn.className = "modal-button";
  autoLine.append(autoToggleWrap, periodSelect, autoRunNowBtn);

  cloudSection.append(cloudHead, backendGrid, banner, encLine, passBox, autoLine);
  root.append(scopeSection, localSection, cloudSection);

  const applyStatus = (next: SettingsSyncStatus): void => {
    state = next;
    renderState();
  };

  const syncRequest = async (
    action: string,
    args?: Record<string, string>,
    body?: string,
  ): Promise<void> => {
    const reply = (await client.request(action, args, body)) as unknown as SettingsSyncStatus;
    if (reply.ok && reply.webdav && reply.gist) {
      applyStatus(reply);
    }
  };

  const openPreviewFlow = async (
    action: "importFile" | "importText" | "prepareSync",
    body?: string,
  ): Promise<void> => {
    busy = true;
    localResult.hidden = true;
    renderState();
    try {
      const reply = (await client.request(action, {}, body)) as unknown as SyncPreviewReply;
      if (reply.canceled) {
        return;
      }
      if (!reply.ok) {
        if (action === "prepareSync") {
          await syncRequest("status");
        } else {
          localResult.hidden = false;
          localResult.dataset.tone = "error";
          localResult.textContent = reply.message || uiT("ui.vbide.settings.backup.local.invalid");
        }
        return;
      }
      openMergeCheckDialog(reply, client, (committed) => {
        if (committed.status) {
          applyStatus(committed.status);
        }
        if (action !== "prepareSync") {
          localResult.hidden = false;
          localResult.dataset.tone = "good";
          localResult.textContent = uiT("ui.vbide.settings.backup.merge.applied");
        }
      });
    } finally {
      busy = false;
      renderState();
    }
  };

  const renderState = (): void => {
    for (const item of scopeItems) {
      if (item.key !== "core") {
        item.checkbox.checked = state.scope[item.key];
      }
    }

    const active = state.activeBackend;
    const isWebDav = active === "webdav";
    webdavCard.btn.classList.toggle("active", isWebDav);
    webdavCard.btn.setAttribute("aria-checked", String(isWebDav));
    gistCard.btn.classList.toggle("active", !isWebDav);
    gistCard.btn.setAttribute("aria-checked", String(!isWebDav));

    webdavCard.meta.textContent = state.webdav.configured
      ? state.webdav.url
      : uiT("ui.vbide.settings.backup.cloud.notConfigured");
    gistCard.meta.textContent = state.gist.configured
      ? state.gist.gistId || uiT("ui.vbide.settings.backup.cloud.configured")
      : uiT("ui.vbide.settings.backup.cloud.notConfigured");

    const activeInfo = isWebDav ? state.webdav : state.gist;
    const backendLabel = isWebDav
      ? uiT("ui.vbide.settings.backup.cloud.webdav")
      : uiT("ui.vbide.settings.backup.cloud.gist");

    let tone: "good" | "warning" | "error" | "muted" = "muted";
    let chipText = uiT("ui.vbide.settings.backup.cloud.notConnected");
    let statusLine = `${backendLabel} · ${chipText}`;
    let metaLine = uiT("ui.vbide.settings.backup.cloud.notConfigured");

    if (busy) {
      chipText = uiT("ui.vbide.settings.backup.cloud.syncing");
      statusLine = `${backendLabel} · ${chipText}`;
    } else if (!activeInfo.configured) {
      // Keep default muted tone and not-connected status.
    } else if (activeInfo.status === "passphrase-locked") {
      tone = "error";
      chipText = uiT("ui.vbide.settings.backup.cloud.passwordWrong");
      statusLine = activeInfo.lastError || chipText;
      passBox.hidden = false;
    } else if (activeInfo.status === "conflict") {
      tone = "warning";
      chipText = uiT("ui.vbide.settings.backup.cloud.conflict");
      statusLine = `${backendLabel} · ${chipText}`;
    } else if (activeInfo.status === "error" || activeInfo.lastError) {
      tone = "error";
      chipText = uiT("ui.vbide.settings.backup.cloud.syncFailed");
      statusLine = activeInfo.lastError || chipText;
    } else {
      tone = "good";
      chipText = uiT("ui.vbide.settings.backup.cloud.connected");
      statusLine = `${backendLabel} · ${chipText}`;
    }

    if (activeInfo.configured) {
      metaLine = activeInfo.lastSyncedAt
        ? uiT("ui.vbide.settings.backup.cloud.lastSync", {
            time: formatTimestamp(activeInfo.lastSyncedAt),
          })
        : uiT("ui.vbide.settings.backup.cloud.noBackup");
    }

    cloudChip.dataset.tone = tone;
    cloudChip.textContent = chipText;
    banner.dataset.tone = tone;
    bannerStatus.textContent = statusLine;
    bannerMeta.textContent = metaLine;

    syncNowBtn.label.textContent =
      activeInfo.status === "conflict"
        ? uiT("ui.vbide.settings.backup.cloud.checkMerge")
        : uiT("ui.vbide.settings.backup.cloud.sync");
    syncNowBtn.btn.disabled = busy || !activeInfo.configured;
    connectBtn.disabled = busy;
    deleteCloudBtn.disabled = busy || !activeInfo.configured || !activeInfo.cloudExists;

    plainBtn.classList.toggle("active", !state.encryptionEnabled);
    plainBtn.setAttribute("aria-checked", String(!state.encryptionEnabled));
    encryptedBtn.classList.toggle("active", state.encryptionEnabled);
    encryptedBtn.setAttribute("aria-checked", String(state.encryptionEnabled));
    changePassBtn.hidden = !state.encryptionEnabled;
    encState.textContent = state.encryptionEnabled
      ? state.hasPassphrase
        ? uiT("ui.vbide.settings.backup.e2ee.remembered")
        : uiT("ui.vbide.settings.backup.e2ee.needsPassword")
      : uiT("ui.vbide.settings.backup.e2ee.plainState");

    autoCheckbox.checked = state.autoSyncEnabled;
    periodSelect.value = String(state.autoSyncIntervalMinutes);
    autoRunNowBtn.disabled = busy || !activeInfo.configured;
  };

  const updateCopy = (): void => {
    scopeTitle.textContent = uiT("ui.vbide.settings.backup.scope.title");
    for (const item of scopeItems) {
      item.labelEl.textContent = uiT(item.labelKey);
    }
    localTitle.textContent = uiT("ui.vbide.settings.backup.local.title");
    exportBtn.label.textContent = uiT("ui.vbide.settings.backup.local.export");
    importBtn.label.textContent = uiT("ui.vbide.settings.backup.local.import");
    pasteSummary.textContent = uiT("ui.vbide.settings.backup.local.paste");
    pasteArea.setAttribute("aria-label", uiT("ui.vbide.settings.backup.local.paste"));
    importPastedBtn.textContent = uiT("ui.vbide.settings.backup.local.importPasted");

    cloudTitle.textContent = uiT("ui.vbide.settings.backup.cloud.title");
    webdavCard.name.textContent = uiT("ui.vbide.settings.backup.cloud.webdav");
    gistCard.name.textContent = uiT("ui.vbide.settings.backup.cloud.gist");
    connectBtn.textContent = uiT("ui.vbide.settings.backup.cloud.connect");
    deleteCloudBtn.textContent = uiT("ui.vbide.settings.backup.cloud.delete");

    encTitle.textContent = uiT("ui.vbide.settings.backup.e2ee.title");
    encSeg.setAttribute("aria-label", uiT("ui.vbide.settings.backup.e2ee.title"));
    plainBtn.textContent = uiT("ui.vbide.settings.backup.e2ee.plain");
    encryptedBtn.textContent = uiT("ui.vbide.settings.backup.e2ee.encrypted");
    changePassBtn.textContent = uiT("ui.vbide.settings.backup.e2ee.change");
    passLbl1.textContent = uiT("ui.vbide.settings.backup.e2ee.password");
    passLbl2.textContent = uiT("ui.vbide.settings.backup.e2ee.confirm");
    savePassBtn.textContent = uiT("ui.vbide.settings.backup.e2ee.save");
    passWarning.textContent = uiT("ui.vbide.settings.backup.connection.warning");

    autoLabel.textContent = uiT("ui.vbide.settings.backup.auto.label");
    periodSelect.setAttribute("aria-label", uiT("ui.vbide.settings.backup.auto.period"));
    for (const opt of periodOptions) {
      opt.el.textContent = uiT(opt.key);
    }
    autoRunNowBtn.textContent = uiT("ui.vbide.settings.backup.auto.now");
    renderState();
  };

  exportBtn.btn.addEventListener("click", () => {
    void (async () => {
      busy = true;
      localResult.hidden = true;
      renderState();
      try {
        const reply = (await client.request("exportFile")) as {
          ok?: boolean;
          canceled?: boolean;
          message?: string;
        };
        if (reply.canceled) return;
        localResult.hidden = false;
        localResult.dataset.tone = reply.ok ? "good" : "error";
        localResult.textContent = reply.ok
          ? uiT("ui.vbide.settings.backup.local.exported")
          : reply.message || uiT("ui.vbide.settings.backup.local.invalid");
      } finally {
        busy = false;
        renderState();
      }
    })();
  });

  importBtn.btn.addEventListener("click", () => {
    void openPreviewFlow("importFile");
  });

  importPastedBtn.addEventListener("click", () => {
    void openPreviewFlow("importText", pasteArea.value);
  });

  webdavCard.btn.addEventListener("click", () => {
    void syncRequest("setBackend", { backend: "webdav" });
  });
  gistCard.btn.addEventListener("click", () => {
    void syncRequest("setBackend", { backend: "gist" });
  });

  syncNowBtn.btn.addEventListener("click", () => {
    void openPreviewFlow("prepareSync");
  });

  connectBtn.addEventListener("click", () => {
    openConnectionDialog(state.activeBackend, state, client, applyStatus);
  });

  deleteCloudBtn.addEventListener("click", () => {
    openDeleteCloudDialog(state.activeBackend, client, applyStatus);
  });

  plainBtn.addEventListener("click", () => {
    passBox.hidden = true;
    passError.hidden = true;
    void syncRequest("setEncryption", {}, JSON.stringify({ enabled: false }));
  });

  encryptedBtn.addEventListener("click", () => {
    passError.hidden = true;
    if (!state.hasPassphrase) {
      passBox.hidden = false;
      passInput1.focus();
    } else {
      void syncRequest("setEncryption", {}, JSON.stringify({ enabled: true }));
    }
  });

  changePassBtn.addEventListener("click", () => {
    passBox.hidden = false;
    passError.hidden = true;
    passInput1.value = "";
    passInput2.value = "";
    passInput1.focus();
  });

  savePassBtn.addEventListener("click", () => {
    const p1 = passInput1.value;
    const p2 = passInput2.value;
    if (!p1 || !p2) {
      passError.hidden = false;
      passError.textContent = uiT("ui.vbide.settings.backup.e2ee.required");
      return;
    }
    if (p1 !== p2) {
      passError.hidden = false;
      passError.textContent = uiT("ui.vbide.settings.backup.e2ee.mismatch");
      return;
    }
    void (async () => {
      passError.hidden = true;
      const reply = (await client.request(
        "setEncryption",
        {},
        JSON.stringify({ enabled: true, passphrase: p1 }),
      )) as unknown as SettingsSyncStatus;
      if (!reply.ok) {
        passError.hidden = false;
        passError.textContent = reply.message || uiT("ui.vbide.settings.backup.e2ee.required");
        return;
      }
      passBox.hidden = true;
      passInput1.value = "";
      passInput2.value = "";
      applyStatus(reply);
    })();
  });

  const saveAutoSync = (): void => {
    void syncRequest(
      "setAutoSync",
      {},
      JSON.stringify({
        enabled: autoCheckbox.checked,
        intervalMinutes: Number(periodSelect.value),
      }),
    );
  };
  autoCheckbox.addEventListener("change", saveAutoSync);
  periodSelect.addEventListener("change", saveAutoSync);

  autoRunNowBtn.addEventListener("click", () => {
    void (async () => {
      busy = true;
      renderState();
      try {
        const reply = (await client.request("runAutoSyncNow")) as { status?: SettingsSyncStatus };
        if (reply.status) {
          applyStatus(reply.status);
        }
      } finally {
        busy = false;
        renderState();
      }
    })();
  });

  updateCopy();
  void syncRequest("status");

  return {
    element: root,
    searchText: () =>
      `${root.textContent ?? ""} backup sync webdav gist export import json encryption`.toLowerCase(),
    refresh: () => {
      void syncRequest("status");
    },
    updateCopy,
  };
}

function makeIconButton(
  id: string,
  codiconClass: string,
): { btn: HTMLButtonElement; label: HTMLSpanElement } {
  const btn = document.createElement("button");
  btn.id = id;
  btn.type = "button";
  btn.className = "modal-button";
  const icon = document.createElement("span");
  icon.className = `codicon ${codiconClass}`;
  icon.setAttribute("aria-hidden", "true");
  const label = document.createElement("span");
  btn.append(icon, label);
  return { btn, label };
}

function makeBackendCard(backend: SyncBackendId): {
  btn: HTMLButtonElement;
  name: HTMLSpanElement;
  meta: HTMLSpanElement;
} {
  const btn = document.createElement("button");
  btn.type = "button";
  btn.className = "sbs-card-btn";
  btn.dataset.backend = backend;
  btn.setAttribute("role", "radio");
  const name = document.createElement("span");
  name.className = "sbs-title";
  const meta = document.createElement("span");
  meta.className = "sbs-meta";
  btn.append(name, meta);
  return { btn, name, meta };
}

function formatTimestamp(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) {
    return iso;
  }
  return d.toLocaleString(undefined, {
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
  });
}
