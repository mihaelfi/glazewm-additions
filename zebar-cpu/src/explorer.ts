import { shellSpawn } from 'zebar';

/** Setup writes the same executable path here and in both widgets' shell permissions. */
export async function openInExplorer(target: string) {
  const response = await fetch('./shell-paths.json', { cache: 'no-store' });
  if (!response.ok) throw new Error(`Could not load Explorer path (${response.status}).`);
  const { explorer } = await response.json();
  if (typeof explorer !== 'string' || !explorer) throw new Error('Missing Explorer path.');
  await shellSpawn(explorer, [target]);
}
