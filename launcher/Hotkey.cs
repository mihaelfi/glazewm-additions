using System.Windows.Input;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>
/// The launcher hotkey as text ("Alt+Space", "Ctrl+Alt+K", "Win+F2") and as <c>RegisterHotKey</c> arguments.
/// Needs Ctrl, Alt or Win, and may not take the launcher's own workspace keys (Alt+0–9, Alt+Shift+0–9, Ctrl+Alt+R).
/// </summary>
internal readonly record struct LauncherHotkey(ModifierKeys Modifiers, Key Key)
{
    public static readonly LauncherHotkey Default = new(ModifierKeys.Alt, Key.Space);

    public uint NativeModifiers =>
        (Modifiers.HasFlag(ModifierKeys.Alt) ? Native.MOD_ALT : 0) |
        (Modifiers.HasFlag(ModifierKeys.Control) ? Native.MOD_CONTROL : 0) |
        (Modifiers.HasFlag(ModifierKeys.Shift) ? Native.MOD_SHIFT : 0) |
        (Modifiers.HasFlag(ModifierKeys.Windows) ? Native.MOD_WIN : 0) |
        Native.MOD_NOREPEAT;

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    public override string ToString() => Format(Modifiers, Key);

    /// <summary>"Ctrl+Alt+Shift+Win+K": the modifiers in that order, then the key.</summary>
    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>(5);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (key != Key.None) parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    private static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
        Key.Return => "Enter",
        Key.Escape => "Esc",
        Key.Prior => "PageUp",
        Key.Next => "PageDown",
        _ => key.ToString(),
    };

    private static readonly Dictionary<string, Key> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = Key.Space, ["enter"] = Key.Return, ["return"] = Key.Return, ["esc"] = Key.Escape, ["escape"] = Key.Escape,
        ["tab"] = Key.Tab, ["del"] = Key.Delete, ["delete"] = Key.Delete, ["ins"] = Key.Insert, ["insert"] = Key.Insert,
        ["pgup"] = Key.Prior, ["pageup"] = Key.Prior, ["pgdn"] = Key.Next, ["pagedown"] = Key.Next,
        ["backspace"] = Key.Back, ["back"] = Key.Back,
    };

    private static readonly Dictionary<string, ModifierKeys> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = ModifierKeys.Control, ["control"] = ModifierKeys.Control, ["alt"] = ModifierKeys.Alt,
        ["shift"] = ModifierKeys.Shift, ["win"] = ModifierKeys.Windows, ["windows"] = ModifierKeys.Windows,
    };

    /// <summary>Reads "Ctrl+Alt+K" (any case, spaces allowed). <paramref name="error"/> says what's wrong otherwise.</summary>
    public static bool TryParse(string? text, out LauncherHotkey hotkey, out string error)
    {
        hotkey = default;
        var modifiers = ModifierKeys.None;
        Key? key = null;
        foreach (var raw in (text ?? "").Split('+'))
        {
            var token = raw.Trim();
            if (token.Length == 0) { error = "it is empty or has an empty part"; return false; }
            if (ModifierNames.TryGetValue(token, out var modifier)) { modifiers |= modifier; continue; }
            if (key is not null) { error = "it has more than one key"; return false; }
            key = ParseKey(token);
            if (key is null) { error = $"\"{token}\" is not a key"; return false; }
        }
        if (key is null) { error = "it has no key, only modifiers"; return false; }
        if (Check(modifiers, key.Value) is { } problem) { error = problem; return false; }
        hotkey = new LauncherHotkey(modifiers, key.Value);
        error = "";
        return true;
    }

    private static Key? ParseKey(string token)
    {
        if (token.Length == 1 && token[0] is >= '0' and <= '9') return Key.D0 + (token[0] - '0');
        if (Names.TryGetValue(token, out var named)) return named;
        // Enum.TryParse would read "12" as a key code; only names are wanted.
        if (token.All(char.IsDigit) || !Enum.TryParse<Key>(token, ignoreCase: true, out var key)) return null;
        return IsModifierKey(key) || key is Key.None or Key.System or Key.ImeProcessed or Key.DeadCharProcessed ? null : key;
    }

    public static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    /// <summary>Why a combination can't be the launcher hotkey, or null when it can.</summary>
    public static string? Check(ModifierKeys modifiers, Key key)
    {
        if (key == Key.None || IsModifierKey(key)) return "it needs a key besides the modifiers";
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0)
            return "it needs Ctrl, Alt or Win, so typing never triggers it";
        bool digit = key is >= Key.D0 and <= Key.D9;
        if (digit && modifiers is ModifierKeys.Alt or (ModifierKeys.Alt | ModifierKeys.Shift))
            return "Alt+0–9 and Alt+Shift+0–9 are the launcher's workspace keys";
        if (key == Key.R && modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
            return "Ctrl+Alt+R is the launcher's workspace sync key";
        return null;
    }
}

/// <summary>
/// Registers the launcher hotkey from <c>settings.json</c> on the launcher window and keeps it in step with the file.
/// At start a key another program holds is retried every 5 s (as Alt+Space always was, for PowerToys Run). A change
/// from the settings window or a hand edit takes the new key only if it can be registered; otherwise the old key stays
/// and <see cref="Status"/> says why. UI thread only.
/// </summary>
internal sealed class HotkeyService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly IntPtr _hwnd;
    private readonly int _id;
    private readonly SettingsStore _settings;
    private DispatcherTimer? _retry;
    private bool _suspended;

    public HotkeyService(IntPtr hwnd, int id, SettingsStore settings, Dispatcher dispatcher)
    {
        _hwnd = hwnd;
        _id = id;
        _settings = settings;
        _settings.Changed += s => dispatcher.BeginInvoke(() => ApplyFromFile(s.Hotkey));
    }

    /// <summary>The key that opens the launcher (or will, once another program releases it).</summary>
    public LauncherHotkey Current { get; private set; } = LauncherHotkey.Default;

    public bool Registered { get; private set; }

    /// <summary>One line for the settings window: what opens the launcher, or what went wrong.</summary>
    public string Status { get; private set; } = "";

    public event Action? StatusChanged;

    public void Start()
    {
        var text = _settings.Current.Hotkey;
        string? note = null;
        if (!LauncherHotkey.TryParse(text, out var hotkey, out var error))
        {
            Log.Error($"hotkey \"{text}\" in settings.json can't be used ({error}); using {LauncherHotkey.Default}");
            note = $"\"{text}\" in settings.json can't be used ({error}). ";
            hotkey = LauncherHotkey.Default;
        }
        Current = hotkey;
        if (Register(hotkey))
        {
            Log.Info($"hotkey {hotkey} registered");
            SetStatus(note + ActiveText);
            return;
        }
        Log.Error($"RegisterHotKey({hotkey}) failed, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}: " +
                  "another program owns it (PowerToys Run?). Retrying every 5 s; 'GlazeLauncher.exe --toggle' works meanwhile.");
        StartRetry(note);
    }

    /// <summary>Makes <paramref name="next"/> the hotkey and saves it, if Windows lets the launcher register it.
    /// Otherwise the current key stays. <paramref name="message"/> is the outcome in words.</summary>
    public bool TryChange(LauncherHotkey next, out string message)
    {
        StopRetry();
        Unregister();
        _suspended = false;
        if (Register(next))
        {
            if (next.ToString() != _settings.Current.Hotkey && !_settings.Update(s => s.Hotkey = next.ToString()))
            {
                Unregister();
                RegisterOrRetry(Current);
                message = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
                SetStatus(message);
                return false;
            }
            Current = next;
            Log.Info($"hotkey {next} registered (changed in the settings window)");
            message = ActiveText;
            SetStatus(message);
            return true;
        }
        int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        Log.Info($"hotkey {next} refused, error {error}; keeping {Current}");
        RegisterOrRetry(Current);
        message = $"{next} is taken by another program or by Windows. {Current} still opens the launcher.";
        SetStatus(message);
        return false;
    }

    /// <summary>Releases the hotkey while the settings window waits for new keys, so pressing the current one reaches it.</summary>
    public void Suspend()
    {
        StopRetry();
        if (Registered) Unregister();
        _suspended = true;
    }

    public void Resume()
    {
        if (!_suspended) return;
        _suspended = false;
        RegisterOrRetry(Current);
    }

    public void Release()
    {
        StopRetry();
        Unregister();
    }

    private string ActiveText => $"{Current} opens the launcher.";

    /// <summary>A hand edit (or our own save, which changes nothing here).</summary>
    private void ApplyFromFile(string text)
    {
        if (!LauncherHotkey.TryParse(text, out var hotkey, out var error))
        {
            Log.Info($"hotkey \"{text}\" in settings.json can't be used ({error}); keeping {Current}");
            SetStatus($"\"{text}\" in settings.json can't be used ({error}). {Current} still opens the launcher.");
            return;
        }
        if (hotkey == Current) return;
        if (_suspended)
        {
            Current = hotkey; // registered on Resume
            return;
        }
        StopRetry();
        Unregister();
        if (Register(hotkey))
        {
            Current = hotkey;
            Log.Info($"hotkey {hotkey} registered (settings.json changed)");
            SetStatus(ActiveText);
            return;
        }
        Log.Info($"hotkey {hotkey} from settings.json refused, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}; keeping {Current}");
        RegisterOrRetry(Current);
        SetStatus($"{hotkey} (from settings.json) is taken by another program or by Windows. {Current} still opens the launcher.");
    }

    private bool Register(LauncherHotkey hotkey)
    {
        Registered = Native.RegisterHotKey(_hwnd, _id, hotkey.NativeModifiers, hotkey.VirtualKey);
        return Registered;
    }

    private void Unregister()
    {
        Native.UnregisterHotKey(_hwnd, _id);
        Registered = false;
    }

    private void RegisterOrRetry(LauncherHotkey hotkey)
    {
        if (!Register(hotkey)) StartRetry(null);
    }

    /// <summary>Takes the key as soon as the other program releases it, without a restart.</summary>
    private void StartRetry(string? note)
    {
        StopRetry();
        SetStatus($"{note}{Current} is held by another program (PowerToys Run?). The launcher tries again every 5 s; " +
                  "GlazeLauncher.exe --toggle works meanwhile.");
        _retry = new DispatcherTimer { Interval = RetryInterval };
        _retry.Tick += (_, _) =>
        {
            if (!Register(Current)) return;
            StopRetry();
            Log.Info($"hotkey {Current} registered (after retry)");
            SetStatus(ActiveText);
        };
        _retry.Start();
    }

    private void StopRetry()
    {
        _retry?.Stop();
        _retry = null;
    }

    private void SetStatus(string status)
    {
        Status = status;
        StatusChanged?.Invoke();
    }
}
