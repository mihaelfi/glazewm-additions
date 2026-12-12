import { WmClient, WmEventType, type SplitContainer, type Window, type Workspace } from 'glazewm';

/** GlazeWM's container type of a window (ContainerType.WINDOW), compared as text so the pure helpers run in tests. */
export const isWindow = (container: Workspace | SplitContainer | Window): container is Window =>
  (container.type as string) === 'window';

export interface WorkspaceApp {
  key: string;
  label: string;
  glyph?: string;
  initials?: string;
  /** Windows of this app in the workspace; set by `appsInWorkspace`. */
  count?: number;
}

const knownApps: [label: string, glyph: string, processes: string[]][] = [
  // Browsers
  ['Firefox', 'nf-fa-firefox', ['firefox']],
  ['Google Chrome', 'nf-fa-chrome', ['chrome']],
  ['Microsoft Edge', 'nf-fa-edge', ['msedge']],

  // Microsoft 365
  ['Microsoft Excel', 'nf-md-microsoft_excel', ['excel']],
  ['Microsoft OneNote', 'nf-md-microsoft_onenote', ['onenote']],
  ['Microsoft Outlook', 'nf-md-microsoft_outlook', ['outlook', 'olk']],
  ['Microsoft PowerPoint', 'nf-md-microsoft_powerpoint', ['powerpnt']],
  ['Microsoft Teams', 'nf-md-microsoft_teams', ['ms-teams', 'teams']],
  ['Microsoft Word', 'nf-md-microsoft_word', ['winword']],
  ['OneDrive', 'nf-md-microsoft_onedrive', ['onedrive']],

  // AI and chat
  ['ChatGPT', 'nf-cod-openai', ['chatgpt']],
  ['Claude', 'nf-cod-claude', ['claude']],
  ['Discord', 'nf-fa-discord', ['discord', 'discordcanary', 'discordptb']],
  ['GitHub Copilot', 'nf-cod-copilot', ['github']],
  ['Signal', 'nf-md-message_outline', ['signal']],
  ['Slack', 'nf-md-slack', ['slack']],
  ['WhatsApp', 'nf-md-whatsapp', ['whatsapp', 'whatsapp.root']],

  // Development
  ['Docker Desktop', 'nf-dev-docker', ['docker desktop', 'docker']],
  ['Git Extensions', 'nf-dev-git', ['gitextensions']],
  ['GitHub Desktop', 'nf-md-github', ['github desktop', 'githubdesktop']],
  ['IntelliJ IDEA', 'nf-dev-intellij', ['idea64', 'idea']],
  ['Notepad++', 'nf-md-note_text', ['notepad++']],
  ['Postman', 'nf-dev-postman', ['postman']],
  ['PuTTY', 'nf-dev-putty', ['putty']],
  ['PyCharm', 'nf-dev-pycharm', ['pycharm', 'pycharm64']],
  ['Rider', 'nf-dev-rider', ['rider64', 'rider']],
  ['Visual Studio', 'nf-md-microsoft_visual_studio', ['devenv']],
  ['Visual Studio Code', 'nf-dev-vscode', ['code', 'code - insiders']],
  ['WebStorm', 'nf-dev-webstorm', ['webstorm64', 'webstorm']],
  ['Wireshark', 'nf-custom-wireshark', ['wireshark']],

  // Terminals and shells
  ['Command Prompt', 'nf-cod-terminal_cmd', ['cmd']],
  ['Console', 'nf-md-console', ['conhost']],
  ['PowerShell', 'nf-cod-terminal_powershell', ['powershell', 'pwsh']],
  ['Windows Terminal', 'nf-md-console', ['windowsterminal', 'wt']],

  // Windows
  ['Calculator', 'nf-md-calculator', ['calculatorapp']],
  ['Calendar', 'nf-md-calendar', ['hxcalendarappimm']],
  ['Character Map', 'nf-md-format_letter_case', ['charmap']],
  ['File Explorer', 'nf-md-folder_outline', ['explorer']],
  ['Notepad', 'nf-md-note_text_outline', ['notepad']],
  ['Remote Desktop', 'nf-md-remote_desktop', ['mstsc']],
  ['Settings', 'nf-md-cog', ['systemsettings']],
  ['Task Manager', 'nf-md-monitor', ['taskmgr']],

  // Media and other
  ['Citrix Workspace', 'nf-md-remote_desktop', ['selfservice']],
  ['FxSound', 'nf-md-equalizer', ['fxsound']],
  ['Jellyfin', 'nf-md-play_circle_outline', ['jellyfinmediaplayer', 'jellyfin desktop']],
  ['Obsidian', 'nf-custom-obsidian', ['obsidian']],
  ['ShareX', 'nf-md-share_variant', ['sharex']],
  ['Spotify', 'nf-fa-spotify', ['spotify']],
  ['Steam', 'nf-fa-steam', ['steam', 'steamwebhelper']],
  ['VLC', 'nf-md-vlc', ['vlc']],
];

/** Families matched by the start of the process name when there's no exact entry; the label stays the process name. */
const appFamilies: [pattern: RegExp, glyph: string][] = [
  [/^(clion|goland|datagrip|phpstorm|rubymine|rustrover|dataspell)/, 'nf-dev-jetbrains'],
  [/^(acrord|acrobat|sumatra)/, 'nf-md-file_pdf_box'],
  [/^(7z|winrar|winzip)/, 'nf-md-zip_box'],
  [/^(ssms|dbeaver|azuredatastudio)/, 'nf-md-database'],
  [/^python/, 'nf-md-language_python'],
];

const appByProcess = new Map(knownApps.flatMap(([label, glyph, processes]) => {
  const app = { key: processes[0], label, glyph };
  return processes.map(process => [process, app]);
}));

export function appForProcess(processName: string): WorkspaceApp | null {
  const label = processName?.trim().replace(/\.exe$/i, '');
  if (!label) return null;

  const key = label.toLowerCase();
  const knownApp = appByProcess.get(key);
  if (knownApp) return knownApp;

  const family = appFamilies.find(([pattern]) => pattern.test(key));
  if (family) return { key, label, glyph: family[1] };

  const [first = '', second] = label.match(/[\p{L}\p{N}]+/gu) ?? [];
  const letters = Array.from(first);
  const initials = second ? letters[0] + Array.from(second)[0] : letters.slice(0, 2).join('');
  return { key, label, initials: initials.toUpperCase() || '?' };
}

export function appsInWorkspace(workspace: Workspace): WorkspaceApp[] {
  const counts = new Map<string, number>();
  const apps = new Map<string, WorkspaceApp>();

  function visit(container: Workspace | SplitContainer | Window) {
    if (isWindow(container)) {
      const app = appForProcess(container.processName);
      if (!app) return;
      counts.set(app.key, (counts.get(app.key) ?? 0) + 1);
      if (!apps.has(app.key)) apps.set(app.key, app);
      return;
    }
    for (const child of container.children) visit(child);
  }

  visit(workspace);
  return [...apps.values()]
    .map(app => ({ ...app, count: counts.get(app.key) ?? 1 }))
    .sort((left, right) => left.label.localeCompare(right.label));
}

/** `Google Chrome (3 windows)`, or just the name for one window. */
export const appWithCount = (app: WorkspaceApp) =>
  (app.count ?? 1) > 1 ? `${app.label} (${app.count} windows)` : app.label;

/** A workspace button's accessible name and tooltip: `Workspace 12: Google Chrome (3 windows), Notepad`. */
export const describeWorkspace = (label: string, apps: readonly WorkspaceApp[]) =>
  `Workspace ${label}: ${apps.map(appWithCount).join(', ') || 'empty'}`;

/**
 * Every workspace on every monitor from GlazeWM, again after each window, workspace, monitor or pause change
 * (event bursts batched for 50 ms; no polling), or `null` while GlazeWM can't be reached. Returns a stop function.
 */
export function watchWorkspaces(onWorkspaces: (workspaces: Workspace[] | null) => void, client = new WmClient()) {
  const events = [
    WmEventType.WINDOW_MANAGED,
    WmEventType.WINDOW_UNMANAGED,
    WmEventType.FOCUSED_CONTAINER_MOVED,
    WmEventType.WORKSPACE_ACTIVATED,
    WmEventType.WORKSPACE_DEACTIVATED,
    WmEventType.WORKSPACE_UPDATED,
    WmEventType.MONITOR_ADDED,
    WmEventType.MONITOR_REMOVED,
    WmEventType.PAUSE_CHANGED,
  ];
  let revision = 0;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let subscription: Promise<unknown> | undefined;

  function refresh() {
    clearTimeout(timer);
    const request = ++revision;
    timer = setTimeout(async () => {
      try {
        const { workspaces } = await client.queryWorkspaces();
        if (request === revision) onWorkspaces(workspaces);
      } catch {
        if (request === revision) onWorkspaces(null);
      }
    }, 50);
  }

  const stopConnect = client.onConnect(() => {
    subscription ??= client.subscribeMany(events, refresh).catch(() => {
      subscription = undefined;
    });
    refresh();
  });
  const stopDisconnect = client.onDisconnect(() => {
    clearTimeout(timer);
    revision++;
    onWorkspaces(null);
  });

  return () => {
    clearTimeout(timer);
    revision++;
    stopConnect();
    stopDisconnect();
    void client.closeConnection().catch(() => {});
  };
}

// Zebar's built-in provider still handles the workspace controls; this adds the apps in each workspace.
export const watchWorkspaceApps = (onApps: (apps: Map<string, WorkspaceApp[]> | null) => void) =>
  watchWorkspaces(workspaces =>
    onApps(workspaces && new Map(workspaces.map(workspace => [workspace.id, appsInWorkspace(workspace)]))));
