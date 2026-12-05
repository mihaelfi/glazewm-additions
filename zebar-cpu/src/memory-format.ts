const mebibyte = 1024 ** 2;
const gibibyte = 1024 ** 3;
const capacity = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });

/** `512 MiB`, `3.4 GiB`; `—` when unknown. RAM and GPU memory. */
export function formatMemory(bytes: number | undefined) {
  if (bytes === undefined) return '—';
  if (bytes >= gibibyte) return `${capacity.format(bytes / gibibyte)} GiB`;
  return `${capacity.format(bytes / mebibyte)} MiB`;
}
