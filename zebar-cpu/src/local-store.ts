// Small state the widgets keep in the webview's local storage. Every widget shares Zebar's origin, so these keys
// are shared too: the bar reads a popup's tab to open it at the right height.

/** Every key, in one place. Old names (`cpu-activity:…`) stay: renaming would drop what users have saved. */
export const storageKeys = {
  /** The last settings seen, so widgets start with the user's layout while the collector starts. */
  settings: 'cpu-activity:settings',
  /** A popup section's collapsed state (`open` / `closed`). */
  section: (scope: string, id: string) => `${scope}-popup:section:${id}`,
  /** The tab a popup showed last (Storage, Network). */
  tab: (scope: string) => `${scope}-popup:tab`,
  /** Total, Read or Write in a Top I/O Processes list. */
  ioMetric: (scope: string) => `${scope}-popup:io-metric`,
};

/** The stored value, or undefined when there is none or storage is unavailable. */
export function readStored(key: string) {
  try {
    return localStorage.getItem(key) ?? undefined;
  } catch {
    return undefined;
  }
}

/** Stores a value; without storage the widget still works for this session. */
export function writeStored(key: string, value: string) {
  try {
    localStorage.setItem(key, value);
  } catch { /* Keeps the value in memory only. */ }
}
