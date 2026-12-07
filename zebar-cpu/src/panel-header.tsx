import { Show, type JSX, type ParentProps } from 'solid-js';
import { openActivityPanel } from './activity-panel';
import { GearIcon } from './bar-icon';

/** Header callout, such as a stressed drive or the active network link. */
export function PanelStatus(props: ParentProps<{ alert?: boolean; title?: string }>) {
  return (
    <span class="panel-status popup-frame" classList={{ alert: props.alert }} role="status" title={props.title}>
      {props.children}
    </span>
  );
}

/** Popup title with an optional status callout, a settings button and a close button. */
export function PanelHeader(props: {
  id: string;
  title: string;
  onClose: () => void;
  icon?: JSX.Element;
  /** Usually a `PanelStatus`, wrapped in `Show` by the caller. */
  status?: JSX.Element;
  /** The Settings popup itself has no settings button. */
  settings?: boolean;
}) {
  function openSettings() {
    // This popup closes on blur when Settings takes focus.
    void openActivityPanel('settings').catch(error => console.error('Could not open settings', error));
  }

  return (
    <header class="panel-header">
      <h1 id={props.id}>{props.icon}{props.title}</h1>
      {props.status}
      <div class="panel-actions">
        <Show when={props.settings !== false}>
          <button class="close-panel popup-frame settings-button" aria-label="Open settings" title="Settings" onClick={openSettings}>
            <GearIcon class="gear-icon" />
          </button>
        </Show>
        <button class="close-panel popup-frame" aria-label={`Close ${props.title}`} title="Close (Esc)" onClick={() => props.onClose()}>×</button>
      </div>
    </header>
  );
}
