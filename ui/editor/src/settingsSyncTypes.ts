/**
 * Client-side types for Settings Backup & Sync RPC responses and requests.
 */

export type SyncBackendId = "webdav" | "gist";

export interface SettingsSyncScope {
  customThemes: boolean;
  keybindings: boolean;
  toolbar: boolean;
  ruleOverrides: boolean;
  snippets: boolean;
  paneLayout: boolean;
}

export interface WebDavStatusSummary {
  configured: boolean;
  url: string;
  username: string;
  allowInsecureHttp: boolean;
  lastSyncedAt: string | null;
  cloudExists: boolean;
  status: string;
  lastError: string | null;
  remoteCommitPendingLocalSync: boolean;
}

export interface GistStatusSummary {
  configured: boolean;
  gistId: string;
  lastSyncedAt: string | null;
  cloudExists: boolean;
  status: string;
  lastError: string | null;
  scopeWarning: string | null;
  remoteCommitPendingLocalSync: boolean;
}

export interface SettingsSyncStatus {
  ok: boolean;
  activeBackend: SyncBackendId;
  scope: SettingsSyncScope;
  encryptionEnabled: boolean;
  hasPassphrase: boolean;
  autoSyncEnabled: boolean;
  autoSyncIntervalMinutes: number;
  webdav: WebDavStatusSummary;
  gist: GistStatusSummary;
  errorCode?: string;
  message?: string;
}

export interface MergeDiffItem {
  id: string;
  path: string;
  group: string;
  entryName: string | null;
  kind: "conflict" | "added" | "localOnly" | "modified";
  localValue: string;
  remoteValue: string;
  recommended: "local" | "cloud" | null;
}

export interface MergeDiffRow {
  localLine: number | null;
  localText: string;
  remoteLine: number | null;
  remoteText: string;
  kind: "same" | "changed" | "added" | "removed";
  itemId: string | null;
}

export interface MergeDiffResult {
  items: MergeDiffItem[];
  rows: MergeDiffRow[];
  conflictCount: number;
  isNoOp: boolean;
}

export interface SyncPreviewReply {
  ok: boolean;
  canceled?: boolean;
  previewId?: string;
  sourceKind?: "local" | "cloud";
  providerId?: string | null;
  remoteExists?: boolean;
  expiresAt?: string;
  diff?: MergeDiffResult;
  errorCode?: string;
  message?: string;
}

export interface ConnectionTestReply {
  ok: boolean;
  errorCode?: string | null;
  message?: string | null;
  scopeWarning?: string | null;
  discoveredLocation?: string | null;
  status?: SettingsSyncStatus;
}

export interface CommitPreviewReply {
  ok: boolean;
  appliedLocally?: boolean;
  uploadedRemotely?: boolean;
  remoteCommitPendingLocalSync?: boolean;
  status?: SettingsSyncStatus;
  errorCode?: string;
  message?: string;
}

export interface SettingsSyncClient {
  request(
    action: string,
    args?: Record<string, string>,
    body?: string,
  ): Promise<Record<string, unknown>>;
}
