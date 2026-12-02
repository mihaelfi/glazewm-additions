import { createSignal, For, onMount, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { useCloseActivityPanel } from './activity-panel';
import { ClockSettings } from './clock-settings';
import { PanelHeader } from './panel-header';
import { formatDriveSize, useDrives } from './drives';
import { requestMetrics, type GpuAdapter } from './metrics-feed';
import { BATTERY_DISPLAY_MODES, type BarItem, type BarLayoutItem, type BatteryDisplay, driveActivityMode, type DriveActivityMode, HISTORY_CHOICES, isCompact, LANGUAGE_DISPLAY_MODES, type LanguageDisplay, MAX_BAR_HEIGHT, METRIC_DISPLAY_MODES, type MetricDisplay, type MetricItem, MIN_BAR_HEIGHT, PANEL_BAR_ITEMS, ScreensChangedError, type Settings, useSettings } from './settings';
import './widget.css';
import './activity-popup.css';
import './clock.css';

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

const isMetricItem = (item: BarLayoutItem): item is MetricItem => PANEL_BAR_ITEMS.some(metric => metric === item);

const screensChanged = 'Your screens changed, so Settings now shows the profile for the new setup. Make the change again if you still want it.';

const formatLastUsed = (time: number) =>
  new Date(time).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' });

function SettingsPanel() {
  const close = useCloseActivityPanel();
  const { settings, profile, profiles, loaded, save, deleteProfile } = useSettings();
  const drives = useDrives();
  const [gpus, setGpus] = createSignal<GpuAdapter[]>([]);
  const [error, setError] = createSignal('');
  const [saving, setSaving] = createSignal(false);

  onMount(() => {
    requestMetrics<{ gpus?: GpuAdapter[] }>('/history?limit=0')
      .then(history => setGpus(history.gpus ?? []))
      .catch(() => setGpus([]));
  });

  async function update(change: Partial<Settings>) {
    if (saving()) return false;
    setSaving(true);
    setError('');
    try {
      await save({ ...settings(), ...change });
      return true;
    } catch (failure) {
      setError(failure instanceof ScreensChangedError ? screensChanged : "Couldn't save your changes. Try again.");
      return false;
    } finally {
      setSaving(false);
    }
  }

  const panelCount = () => PANEL_BAR_ITEMS.filter(item => settings().bar[item]).length;
  const driveShown = (letter: string) => settings().drives?.includes(letter) ?? true;
  const shownDriveCount = () => drives().filter(drive => driveShown(drive.letter)).length;

  function toggleDrive(letter: string, shown: boolean) {
    const letters = drives().map(drive => drive.letter).filter(other => other === letter ? shown : driveShown(other));
    // Every drive selected means "all", so drives added later appear too.
    update({ drives: letters.length === drives().length ? null : letters });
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

  async function forgetProfile(key: string) {
    if (saving()) return;
    setSaving(true);
    setError('');
    try {
      await deleteProfile(key);
    } catch (failure) {
      setError(failure instanceof ScreensChangedError ? screensChanged : "Couldn't delete that screen setup. Try again.");
    } finally {
      setSaving(false);
    }
  }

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
      <PanelHeader id="settings-title" title="Settings" onClose={close} settings={false} icon={
        <svg class="bar-icon gear-icon" viewBox="0 0 20 20" aria-hidden="true">
          <circle cx="10" cy="10" r="7" fill="none" stroke="currentColor" stroke-width="3" stroke-dasharray="2.75 2.75" />
          <circle cx="10" cy="10" r="4.6" fill="none" stroke="currentColor" stroke-width="2" />
        </svg>
      } />

      <div class="settings-scroll">
      <Show when={loaded()} fallback={<p class="process-status" role="status">Loading settings…</p>}>
        <Show when={error()}><p class="settings-note clock-error" role="alert">{error()}</p></Show>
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
                  {item === 'tilingDirection'
                    ? <span class="check-row settings-bar-control-label">{barLabels[item]}</span>
                    : visibilityToggle(item)}
                  <Show when={item === 'language'}>
                    <select
                      aria-label="Input language display"
                      value={settings().languageDisplay}
                      disabled={!settings().bar.language}
                      onChange={event => void update({ languageDisplay: event.currentTarget.value as LanguageDisplay })}
                    >
                      <For each={LANGUAGE_DISPLAY_MODES}>
                        {mode => <option value={mode}>{languageDisplayLabels[mode]}</option>}
                      </For>
                    </select>
                  </Show>
                  <Show when={item === 'battery'}>
                    <select
                      aria-label="Battery display"
                      value={settings().batteryDisplay}
                      disabled={!settings().bar.battery}
                      onChange={event => void update({ batteryDisplay: event.currentTarget.value as BatteryDisplay })}
                    >
                      <For each={BATTERY_DISPLAY_MODES}>
                        {mode => <option value={mode}>{batteryDisplayLabels[mode]}</option>}
                      </For>
                    </select>
                  </Show>
                  <Show when={isMetricItem(item) && item}>
                    {metric => (
                      <select
                        aria-label={`${barLabels[metric()]} display`}
                        value={settings().metricDisplay[metric()]}
                        disabled={!settings().bar[metric()]}
                        onChange={event => void update({
                          metricDisplay: { ...settings().metricDisplay, [metric()]: event.currentTarget.value as MetricDisplay },
                        })}
                      >
                        <For each={METRIC_DISPLAY_MODES}>
                          {mode => <option value={mode}>{metricDisplayLabels[mode]}</option>}
                        </For>
                      </select>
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
                      <select
                        aria-label={`${drive.letter}: activity on the bar`}
                        value={driveActivityMode(settings(), drive.letter)}
                        disabled={!driveShown(drive.letter) || isCompact(settings(), 'storage')}
                        onChange={event => changeDriveActivity(drive.letter, event.currentTarget.value as DriveActivityMode)}
                      >
                        <option value="none">None</option>
                        <option value="marks">Activity marks</option>
                        <option value="rates">Live rates</option>
                      </select>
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
