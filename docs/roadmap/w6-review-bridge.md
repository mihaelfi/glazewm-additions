# W6 · Link a browser review to its local checkout

[Task order](README.md) · Depends on [W3](w3-plugin-context.md), [D3](d3-help.md) · Area guides [launcher](../launcher.md), [plugins](../plugins.md)

**First usable flow.** In settings pair one browser host and repository with one user-selected trusted local checkout. In a matching review's `#` menu show **Focus local checkout**. In its editor offer **Back to review** for that exact live tab. Scope the first implementation to open targets and a single supported review host.

## Build in order

1. Store a removable explicit mapping (host, repository ID, profile and local root). Show the folder and known branch when choosing. Never infer a binding from similar names. Keep transient review and tab IDs in memory only. Forget invalidates active links. Exclude private contexts.
2. Resolve the original foreground identity from W3 and a matching editor workspace. Use live capabilities. If several roots or reviews match, show a picker. If none match, keep today's actions and expose setup via Help. Revalidate on selection and wait for focus confirmation.
3. Extend one action at a time. **Open changed file** requires an explicit provider-supplied relative path, user preview and editor-side verification that the actual resolved file stays within the chosen checkout, including links. Hide if revision compatibility is uncertain. **Show build tab** and **Focus project terminal** require an exact paired open target. Never run a build, shell text, checkout, external URL or navigation based on page content.

## Prove it

In this repo test with a fake browser and editor. In the [adapter repo](https://github.com/mihaelfi/glazelauncher-plugins) verify the same contract on a disposable project. Cover forks, two branches, traversal, disconnected editor, changed review, stale foreground handle, private tab and removal. Record host-only and end-to-end status separately.
