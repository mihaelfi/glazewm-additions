import { createSignal, For, onMount, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { useCloseActivityPanel } from './activity-panel';
import { GearIcon } from './bar-icon';
import { ClockSettings } from './clock-settings';
import { PanelHeader } from './panel-header';
import { formatDriveSize, useDrives } from './drives';
import { requestMetrics, type GpuAdapter } from './collector';
import { BATTERY_DISPLAY_MODES, type BarItem, type BarLayoutItem, type BatteryDisplay, DRIVE_ACTIVITY_MODES, driveActivityMode, type DriveActivityMode, HISTORY_CHOICES, isCompact, LANGUAGE_DISPLAY_MODES, type LanguageDisplay, MAX_BAR_HEIGHT, METRIC_DISPLAY_MODES, type MetricDisplay, type MetricItem, MIN_BAR_HEIGHT, PANEL_BAR_ITEMS, ScreensChangedError, type Settings, toggledDrives, useSettings } from './settings';
import './widget.css';
import './activity-popup.css';
import './settings.css';

const barLabels: Record<BarLayoutItem, string> = {
  battery: 'Battery',
  storage: 'Storage',
  ram: 'RAM',
  cpu: 'CPU',
  gpu: 'GPU',
  tilingDirection: 'Tiling direction',
  weather: 'Weather',
  language: 'Input language',
  network: 'Network',
};

const languageDisplayLabels: Record<LanguageDisplay, string> = {
  code: 'Code only',
  codeAndFlag: 'Code and flag',
  flag: 'Flag only',
};

const batteryDisplayLabels: Record<BatteryDisplay, string> = {
  both: 'Icon and number',
  number: 'Number only',
  icon: 'Icon only',
};

const metricDisplayLabels: Record<MetricDisplay, string> = {
  graph: 'Graph',
  compact: 'Compact',
};

const driveActivityLabels: Record<DriveActivityMode, string> = {
  none: 'None',
  marks: 'Activity marks',
  rates: 'Live rates',
};

const isMetricItem = (item: BarLayoutItem): item is MetricItem => PANEL_BAR_ITEMS.some(metric => metric === item);

/** A choice of how a bar item shows, next to its checkbox in Bar layout. */
function DisplaySelect<Mode extends string>(props: {
  label: string;
  value: Mode;
  modes: readonly Mode[];
  labels: Record<Mode, string>;
  disabled: boolean;
  onChange: (mode: Mode) => void;
}) {
  return (
    <select aria-label={props.label} value={props.value} disabled={props.disabled}
      onChange={event => props.onChange(event.currentTarget.value as Mode)}>
      <For each={props.modes}>{mode => <option value={mode}>{props.labels[mode]}</option>}</For>
    </select>
  );
}

const screensChanged = 'Your screens changed, so Settings now shows the profile for the new setup. Make the change again if you still want it.';

const formatLastUsed = (time: number) =>
  new Date(time).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' });

function SettingsPanel() {
  const close = useCloseActivityPanel();
  const { settings, profile, profiles, notice, loaded, save, deleteProfile } = useSettings();
  const drives = useDrives();
  const [gpus, setGpus] = createSignal<GpuAdapter[]>([]);
  const [error, setError] = createSignal('');
  const [saving, setSaving] = createSignal(false);

  onMount(() => {
    requestMetrics<{ gpus?: GpuAdapter[] }>('/history?limit=0')
      .then(history => setGpus(history.gpus ?? []))
      .catch(() => setGpus([]));
  });

  /** Runs one change at a time, with the fieldset disabled meanwhile; a failure shows `failed` (or why the screens
   * changed). True when it worked. */
  async function whileSaving(change: () => Promise<unknown>, failed: string) {
    if (saving()) return false;
    setSaving(true);
    setError('');
    try {
      await change();
      return true;
    } catch (failure) {
      setError(failure instanceof ScreensChangedError ? screensChanged : failed);
      return false;
    } finally {
      setSaving(false);
    }
  }

  const update = (change: Partial<Settings>) =>
    whileSaving(() => save({ ...settings(), ...change }), "Couldn't save your changes. Try again.");

  const panelCount = () => PANEL_BAR_ITEMS.filter(item => settings().bar[item]).length;
  const driveShown = (letter: string) => settings().drives?.includes(letter) ?? true;
  const shownDriveCount = () => drives().filter(drive => driveShown(drive.letter)).length;

  function toggleDrive(letter: string, shown: boolean) {
    const present = drives().map(drive => drive.letter);
    void update({ drives: toggledDrives(settings().drives, present, letter, shown) });
  }

  function changeDriveActivity(letter: string, mode: DriveActivityMode) {
    const driveActivity = { ...settings().driveActivity };
    if (mode === 'none') delete driveActivity[letter];
    else driveActivity[letter] = mode;
    void update({ driveActivity });
  }

  function visibilityToggle(item: BarItem) {
    const checked = () => settings().bar[item];
    const locked = () => PANEL_BAR_ITEMS.some(panel => panel === item) && checked() && panelCount() === 1;
    return (
      <label class="check-row" title={locked() ? 'Keep at least one activity panel on the bar' : undefined}>
        <input
          type="checkbox"
          checked={checked()}
          disabled={locked()}
          onChange={event => void update({ bar: { ...settings().bar, [item]: event.currentTarget.checked } })}
        />
        {barLabels[item]}
      </label>
    );
  }

  async function moveBarItem(item: BarLayoutItem, offset: -1 | 1, button: HTMLButtonElement) {
    const barOrder = [...settings().barOrder];
    const from = barOrder.indexOf(item);
    const to = from + offset;
    if (from < 0 || to < 0 || to >= barOrder.length) return;
    [barOrder[from], barOrder[to]] = [barOrder[to], barOrder[from]];
    await update({ barOrder });
    if (document.activeElement === document.body) {
      const target = button.disabled ? button.parentElement?.querySelector<HTMLButtonElement>('button:enabled') : button;
      target?.focus();
    }
  }

  const forgetProfile = (key: string) =>
    whileSaving(() => deleteProfile(key), "Couldn't delete that screen setup. Try again.");

  const otherProfiles = () => profiles().filter(other => other.key !== profile()?.key);

  const ScreenProfileSection = () => (
    <section class="settings-section popup-frame" aria-labelledby="profile-setting">
      <h2 id="profile-setting">Screen profile</h2>
      <Show when={profile()} fallback={<p>Bar height and Bar layout apply to every screen setup.</p>}>
        {active => (
          <>
            <p class="settings-profile-active" title={active().key}>{active().name}</p>
            <p>Bar height and Bar layout are saved for each screen setup and switch when the screens change. A new
              setup starts with the current layout. Other settings are shared.</p>
          </>
        )}
      </Show>
      <Show when={otherProfiles().length}>
        <h3 class="settings-subheading" id="other-profiles">Other screen setups</h3>
        <ul class="check-list settings-profiles" aria-labelledby="other-profiles">
          <For each={otherProfiles()}>
            {other => (
              <li class="settings-profile" title={other.key}>
                <span class="settings-profile-name">{other.name}</span>
                <small>Last used {formatLastUsed(other.lastUsed)}</small>
                <button type="button" aria-label={`Delete ${other.name}`} onClick={() => void forgetProfile(other.key)}>
                  Delete
                </button>
              </li>
            )}
          </For>
        </ul>
      </Show>
    </section>
  );

  return (
    <main class="panel popup-frame activity-popup settings-panel" aria-labelledby="settings-title">
      <PanelHeader id="settings-title" title="Settings" onClose={close} settings={false}
        icon={<GearIcon class="bar-icon gear-icon" />} />

      <div class="settings-scroll">
      <Show when={loaded()} fallback={<p class="process-status" role="status">Loading settings…</p>}>
        <Show when={error()}><p class="settings-note popup-error" role="alert">{error()}</p></Show>
        <Show when={notice()}>{text => <p class="settings-note popup-error" role="status">{text()}</p>}</Show>
        <fieldset class="settings-fields" disabled={saving()} aria-label="Widget settings">
        <ScreenProfileSection />
        <ClockSettings format={settings().clockFormat} onSave={clockFormat => update({ clockFormat })}
          repeatTimerChime={settings().repeatTimerChime} onRepeatTimerChimeChange={repeatTimerChime => void update({ repeatTimerChime })} />
        <section class="settings-section popup-frame" aria-labelledby="history-setting">
          <h2 id="history-setting">History</h2>
          <p>How far back graphs, heatmaps and process averages look.</p>
          <div class="segmented" role="radiogroup" aria-labelledby="history-setting">
            <For each={HISTORY_CHOICES}>
              {minutes => (
                <button
                  role="radio"
                  aria-checked={settings().historyMinutes === minutes}
                  onClick={() => update({ historyMinutes: minutes })}
                >
                  {minutes} min
                </button>
              )}
            </For>
          </div>
        </section>

        <section class="settings-section popup-frame" aria-labelledby="bar-height-setting">
          <h2 id="bar-height-setting">Bar height</h2>
          <label class="settings-bar-height">
            <select aria-label="Bar height" value={settings().barHeight}
              onChange={event => update({ barHeight: Number(event.currentTarget.value) })}>
              <For each={Array.from({ length: MAX_BAR_HEIGHT - MIN_BAR_HEIGHT + 1 }, (_, index) => index + MIN_BAR_HEIGHT)}>
                {height => <option value={height}>{height} px</option>}
              </For>
            </select>
          </label>
          <p>GlazeWM’s top gap controls the space above tiled windows.<Show when={profile()}> Saved for this screen setup.</Show></p>
        </section>
        <section class="settings-section popup-frame" aria-labelledby="bar-setting">
          <h2 id="bar-setting">Bar layout</h2>
          <p>Top to bottom here is left to right on the bar.<Show when={profile()}> Saved for this screen setup.</Show></p>
          <ol class="check-list settings-bar-order" aria-labelledby="bar-setting">
            <For each={settings().barOrder}>
              {(item, index) => (
                <li class="settings-bar-row">
                  {visibilityToggle(item)}
                  <Show when={item === 'language'}>
                    <DisplaySelect label="Input language display" value={settings().languageDisplay}
                      modes={LANGUAGE_DISPLAY_MODES} labels={languageDisplayLabels} disabled={!settings().bar.language}
                      onChange={languageDisplay => void update({ languageDisplay })} />
                  </Show>
                  <Show when={item === 'battery'}>
                    <DisplaySelect label="Battery display" value={settings().batteryDisplay}
                      modes={BATTERY_DISPLAY_MODES} labels={batteryDisplayLabels} disabled={!settings().bar.battery}
                      onChange={batteryDisplay => void update({ batteryDisplay })} />
                  </Show>
                  <Show when={isMetricItem(item) && item}>
                    {metric => (
                      <DisplaySelect label={`${barLabels[metric()]} display`} value={settings().metricDisplay[metric()]}
                        modes={METRIC_DISPLAY_MODES} labels={metricDisplayLabels} disabled={!settings().bar[metric()]}
                        onChange={mode => void update({ metricDisplay: { ...settings().metricDisplay, [metric()]: mode } })} />
                    )}
                  </Show>
                  <div class="settings-bar-actions">
                    <button type="button" disabled={index() === 0}
                      aria-label={`Move ${barLabels[item]} up`}
                      onClick={event => void moveBarItem(item, -1, event.currentTarget)}>↑</button>
                    <button type="button" disabled={index() === settings().barOrder.length - 1}
                      aria-label={`Move ${barLabels[item]} down`}
                      onClick={event => void moveBarItem(item, 1, event.currentTarget)}>↓</button>
                  </div>
                </li>
              )}
            </For>
          </ol>
        </section>

        <section class="settings-section popup-frame" aria-labelledby="workspaces-setting">
          <h2 id="workspaces-setting">Workspaces</h2>
          <label class="check-row">
            <input type="checkbox" checked={settings().keepWorkspaceInView}
              onChange={event => void update({ keepWorkspaceInView: event.currentTarget.checked })} />
            Keep the shown workspace in view when they don’t all fit
          </label>
          <label class="check-row">
            <input type="checkbox" checked={settings().workspaceWindowList}
              onChange={event => void update({ workspaceWindowList: event.currentTarget.checked })} />
            Right-click a workspace (or press the Menu key on it) to list its windows
          </label>
          <label class="check-row">
            <input type="checkbox" checked={settings().workspaceAppCounts}
              onChange={event => void update({ workspaceAppCounts: event.currentTarget.checked })} />
            Show how many windows an app has beside its icon
          </label>
          <label class="check-row">
            <input type="checkbox" checked={settings().processWindowList}
              onChange={event => void update({ processWindowList: event.currentTarget.checked })} />
            Show windows button on the popups’ process lists
          </label>
        </section>

        <section class="settings-section popup-frame" aria-labelledby="network-setting">
          <h2 id="network-setting">Network</h2>
          <label class="check-row">
            <input type="checkbox" checked={settings().showInternetStatus}
              onChange={event => void update({ showInternetStatus: event.currentTarget.checked })} />
            Show internet status on the bar
          </label>
        </section>

        <section class="settings-section popup-frame" aria-labelledby="drives-setting">
          <h2 id="drives-setting">Drives</h2>
          <p>Choose which drives to show and what each shows beside its capacity ring on the bar: Activity marks draws a small graph of reads (above) and writes (below), Live rates shows both speeds. The popup shows every selected drive.</p>
          <Show when={isCompact(settings(), 'storage')}>
            <p class="settings-note">Storage is compact on the bar, so it shows each drive’s used space only. The activity choices apply again in Graph.</p>
          </Show>
          <Show when={drives().length} fallback={<p>Looking for drives…</p>}>
            <div class="check-list">
              <For each={drives()}>
                {drive => {
                  const locked = () => driveShown(drive.letter) && shownDriveCount() === 1;
                  return (
                    <div class="settings-drive">
                      <label class="check-row" title={locked() ? 'Keep at least one drive' : undefined}>
                        <input
                          type="checkbox"
                          checked={driveShown(drive.letter)}
                          disabled={locked()}
                          onChange={event => toggleDrive(drive.letter, event.currentTarget.checked)}
                        />
                        <b>{drive.letter}:</b>
                        <span class="settings-drive-name" title={drive.label}>{drive.label}</span>
                        <small>{formatDriveSize(drive.total)}</small>
                      </label>
                      <DisplaySelect label={`${drive.letter}: activity on the bar`}
                        value={driveActivityMode(settings(), drive.letter)} modes={DRIVE_ACTIVITY_MODES}
                        labels={driveActivityLabels}
                        disabled={!driveShown(drive.letter) || isCompact(settings(), 'storage')}
                        onChange={mode => changeDriveActivity(drive.letter, mode)} />
                    </div>
                  );
                }}
              </For>
            </div>
          </Show>
        </section>

        <section class="settings-section popup-frame" aria-labelledby="gpu-setting">
          <h2 id="gpu-setting">GPU on the bar</h2>
          <Show
            when={gpus().length > 1}
            fallback={<p>{gpus().length ? `Only one GPU found: ${gpus()[0].name}.` : 'No GPU data available.'}</p>}
          >
            <div class="check-list" role="radiogroup" aria-labelledby="gpu-setting">
              <label class="check-row">
                <input
                  type="radio"
                  name="gpu"
                  checked={settings().gpuAdapter === null}
                  onChange={() => update({ gpuAdapter: null })}
                />
                Automatic <small>most video memory ({gpus()[0].name})</small>
              </label>
              <For each={gpus()}>
                {gpu => (
                  <label class="check-row">
                    <input
                      type="radio"
                      name="gpu"
                      checked={settings().gpuAdapter === gpu.name}
                      onChange={() => update({ gpuAdapter: gpu.name })}
                    />
                    {gpu.name}
                  </label>
                )}
              </For>
            </div>
          </Show>
        </section>

        </fieldset>
      </Show>
      </div>
    </main>
  );
}

render(() => <SettingsPanel />, document.getElementById('root')!);
