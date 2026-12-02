// Runs the front-end unit tests in `tests/` with Node's built-in runner. esbuild (installed with Vite)
// bundles each test with the source it imports; Zebar, Tauri and GlazeWM only exist inside a widget,
// so they're replaced by empty modules, and JSX is compiled to a stub that's never called. Tests cover
// the pure helpers, not rendering.
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { build } from 'esbuild';

const testsDir = fileURLToPath(new URL('../tests', import.meta.url));
const tests = readdirSync(testsDir).filter(name => name.endsWith('.test.ts'));
const outDir = mkdtempSync(join(tmpdir(), 'zebar-cpu-tests-'));

const widgetOnly = {
  name: 'widget-only',
  setup(context) {
    context.onResolve({ filter: /^(zebar|glazewm|@tauri-apps\/.*)$/ }, args => ({ path: args.path, namespace: 'stub' }));
    context.onLoad({ filter: /.*/, namespace: 'stub' }, () => ({ contents: 'module.exports = {};', loader: 'js' }));
  },
};

try {
  await build({
    entryPoints: tests.map(name => join(testsDir, name)),
    outdir: outDir,
    outExtension: { '.js': '.mjs' },
    bundle: true,
    platform: 'node',
    format: 'esm',
    target: 'node22',
    logLevel: 'warning',
    jsx: 'transform',
    jsxFactory: '__jsx',
    jsxFragment: '__jsx',
    banner: { js: 'const __jsx = () => null;' },
    loader: { '.css': 'empty', '.woff2': 'empty' },
    plugins: [widgetOnly],
  });
  const files = readdirSync(outDir).filter(name => name.endsWith('.mjs')).map(name => join(outDir, name));
  const result = spawnSync(process.execPath, ['--test', ...files], { stdio: 'inherit' });
  process.exitCode = result.status ?? 1;
} finally {
  rmSync(outDir, { recursive: true, force: true });
}
