// Small pieces Storage and Network Activity share: the summary row's cells and the graph legend.
import { Show } from 'solid-js';
import { Quantity } from './meters';

/** One number in a popup's summary row (`.activity-stats`) or a tile's rate list: label, value and unit. */
export function StatCell(props: {
  label: string;
  parts: { value: string; unit?: string } | undefined;
  /** The series colour this value belongs to: `first` (`--c1`) or `second` (`--c2`). */
  swatch?: 'first' | 'second';
  /** The summary row's headline value, in the widget hue. */
  key?: boolean;
}) {
  return (
    <div classList={{ key: props.key }}>
      <dt><Show when={props.swatch}><i class="swatch" classList={{ second: props.swatch === 'second' }} /></Show>{props.label}</dt>
      <dd><Quantity value={props.parts?.value ?? '—'} unit={props.parts?.unit} /></dd>
    </div>
  );
}

/** A two-series graph's legend with its shared scale and window, for a card heading. */
export function GraphLegend(props: { first: string; second: string; scale: string; window: string }) {
  return (
    <>
      <span class="graph-legend"><i class="swatch" />{props.first}</span>
      <span class="graph-legend"><i class="swatch second" />{props.second}</span>
      <span class="graph-scale">±{props.scale} · {props.window}</span>
    </>
  );
}
