import { createSignal, For } from 'solid-js';
import { BarIcon } from './bar-icon';
import { readStored, storageKeys, writeStored } from './local-store';

type IconName = Parameters<typeof BarIcon>[0]['name'];

export interface PanelTab<T extends string> {
  id: T;
  label: string;
  icon: IconName;
}

/** The tab a popup showed last, saved in the widgets' shared local storage; the bar sizes the popup for it. */
export const savedPanelTab = (scope: string) => readStored(storageKeys.tab(scope));

/**
 * The selected tab, starting from the one shown last. `onChange` runs after the user picks another tab (Storage
 * and Network resize their window there).
 */
export function usePanelTab<T extends string>(scope: string, tabs: readonly PanelTab<T>[], onChange?: (tab: T) => void) {
  const saved = savedPanelTab(scope);
  const [tab, setTab] = createSignal<T>(tabs.find(candidate => candidate.id === saved)?.id ?? tabs[0].id);
  const select = (next: T) => {
    setTab(() => next);
    writeStored(storageKeys.tab(scope), next);
    onChange?.(next);
  };
  return [tab, select] as const;
}

/** Icon tabs under a popup's header (Clock, Storage, Network). Panels use `${scope}-view-${id}` as their id. */
export function PanelTabs<T extends string>(props: {
  scope: string;
  label: string;
  tabs: readonly PanelTab<T>[];
  selected: T;
  onSelect: (tab: T) => void;
}) {
  function onKeyDown(event: KeyboardEvent) {
    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
    event.preventDefault();
    const index = props.tabs.findIndex(tab => tab.id === props.selected);
    const last = props.tabs.length - 1;
    const next = event.key === 'Home' ? 0 : event.key === 'End' ? last
      : event.key === 'ArrowLeft' ? (index + last) % props.tabs.length : (index + 1) % props.tabs.length;
    props.onSelect(props.tabs[next].id);
    document.getElementById(`${props.scope}-tab-${props.tabs[next].id}`)?.focus();
  }

  return (
    <div class="popup-tabs popup-frame activity-card" role="tablist" aria-label={props.label} onKeyDown={onKeyDown}
      style={{ '--tab-count': props.tabs.length }}>
      <For each={props.tabs}>{tab => (
        <button type="button" role="tab" id={`${props.scope}-tab-${tab.id}`} aria-controls={`${props.scope}-view-${tab.id}`}
          aria-selected={props.selected === tab.id} tabIndex={props.selected === tab.id ? 0 : -1}
          onClick={() => props.onSelect(tab.id)}>
          <BarIcon name={tab.icon} />
          {tab.label}
        </button>
      )}</For>
    </div>
  );
}
