# W11 · Find windows from a busy process row

[Task order](README.md) · Depends on [W10](w10-workspace-picker.md) · Area guides [launcher](../launcher.md), [zebar](../zebar.md)

**Interaction.** Add **Show windows** to compatible Zebar process rows without changing row expansion or process controls. Reuse W10's show-only launcher picker. Even for one match the user chooses whether to focus it. This command never terminates or changes a process.

## Build

- Review `process-history.tsx`, `io-processes.tsx` and current process snapshots. Use the row’s existing PID and a verified process lifetime marker where available. Validate on click and again in the launcher. A PID by itself can be reused. Forward typed numeric fields through a narrow command, never window titles or command lines. Keep this task within existing data. If a reliable marker is unavailable, support only an explicitly labeled app-level fallback from a verified app identity or show why the action is unavailable.
- Show exact top-level windows first. For a browser worker or related process only offer **All windows for this app** when ownership can be verified. Never identify a specific tab or document from process usage. For a service with no window show an explanation. Clear and Back use the same semantics as W10.
- Keep existing sampling rates and collector API. Handle stale processes without blocking UI. Reject malformed, inaccessible and obsolete targets gracefully.

## Prove it

Exercise PID reuse, a browser worker, two same-name executables, a process that exited during selection, a service and a missing launcher. Check both suites and keyboard navigation. Confirm no extra recurring work.
