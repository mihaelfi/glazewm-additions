# D3 · Make Help searchable and reversible

[Task order](README.md) · Depends on [D2](d2-discovery-controls.md) · Area guides [launcher](../launcher.md)

**Interaction.** Help / F1 opens an in-launcher guide over the current view. `!` stays the existing Keys provider. Add Help to All and Commands under exact `help`, `tips`, `shortcuts` as a normal navigational result. A user-defined exact alias keeps precedence. No new global hotkey. Keep Help independent of the Keys switch.

## Navigation

1. Capture a return frame with open generation, scope, raw text and caret/selection, selected result ID, list offset, folder path/sort, action owner and submenu ID chain. Keep transient values in memory only. Disarm pending confirmations. Do not persist clipboard data, private text or an input draft. Clear frames on close.
2. Use a separate Help mode with search placeholder “What do you want to do?”, a visible Back button, Keyboard shortcuts entry, and a short initial set relevant to the foreground and selected result. Partition the full list into windows, search, files, browser, clipboard, settings, bar and plugins. Use the existing list virtualization. Match plain words against the D1 fields for now. Keep punctuation literal in Help. Never route its text to the normal providers.
3. Each row has an outcome, example, available shortcut and clear next verb such as “Choose workspace”. Enter or click prepares the D1 route. For an unavailable topic give the reason and a route to the appropriate setting or instructions. Never toggle a switch, invoke a plugin, send data, or move a window while exploring.
4. Esc backs out one level. F1 again returns to the original frame. While help is on screen, background replies may update caches only. Resolve owner IDs afresh on return. If the owner disappeared, restore the nearest valid parent and announce why. Do not revive a confirmation. After actual execution use the normal close path.

## Prove it

Exercise F1 over text, Keys, folder browsing, Ctrl+K, alias input, a disabled Keys provider, a plugin disappearing and a row removed by refresh. Verify no mutation or external calls from Help. Test typing `#`, `??`, `@3` and `*` literally. Update first-run text and `KeyCatalog` so F1 and `!` describe the right destinations. Check existing installer smoke expectations if the Keys UI text changed.
