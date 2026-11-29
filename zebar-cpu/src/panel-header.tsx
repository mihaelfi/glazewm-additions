import { Show, type JSX, type ParentProps } from 'solid-js';
import { openActivityPanel } from './activity-panel';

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
            <svg class="gear-icon" viewBox="0 0 20 20" aria-hidden="true">
              {/* Dashes on the outer ring form the teeth. */}
              <circle cx="10" cy="10" r="7" fill="none" stroke="currentColor" stroke-width="3" stroke-dasharray="2.75 2.75" />
              <circle cx="10" cy="10" r="4.6" fill="none" stroke="currentColor" stroke-width="2" />
            </svg>
          </button>
        </Show>
        <button class="close-panel popup-frame" aria-label={`Close ${props.title}`} title="Close (Esc)" onClick={() => props.onClose()}>×</button>
      </div>
    </header>
  );
}
