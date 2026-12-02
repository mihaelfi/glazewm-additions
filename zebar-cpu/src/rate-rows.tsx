import { createMemo, type JSX } from 'solid-js';

/**
 * One line of a stacked rate pair on the bar: a short label (`R`, `↓`), a fixed-width value and its unit,
 * so the card doesn't jitter as the numbers change. `second` takes the card's `--c2` tone, else `--c1`.
 * Used by the storage card's Live rates and the network card.
 */
export function RateRow(props: {
  label: JSX.Element;
  bytes: number | null | undefined;
  parts: (bytes: number | null | undefined) => { value: string; unit: string };
  second?: boolean;
  /** Extra class on the label, for a card that colours it differently (the network arrows). */
  labelClass?: string;
}) {
  const parts = createMemo(() => props.parts(props.bytes));
  return (
    <span class="bar-rate" classList={{ idle: !props.bytes }}>
      <b class={`${props.second ? 'bar-rate-second' : 'bar-rate-first'} ${props.labelClass ?? ''}`}>{props.label}</b>
      <span class="bar-rate-value">{parts().value}</span>
      <span class="bar-rate-unit">{parts().unit}</span>
    </span>
  );
}
