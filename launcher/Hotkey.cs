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

/// <summary>Which setting a <see cref="HotkeyService"/> registers and how it talks about it.</summary>
/// <param name="Name">For the log: "hotkey" (the launcher's, as its lines always said) or "keys hotkey".</param>
/// <param name="Fallback">Used when the text can't be read; null makes the key optional (empty = none).</param>
/// <param name="Purpose">"opens the launcher": the status line says "Alt+Space opens the launcher."</param>
/// <param name="WhileHeld">Ends the status line "Alt+Space is held by another program…" while it does.</param>
/// <param name="RetryLog">The log line's advice while another program holds the key.</param>
internal sealed record HotkeySpec(
    string Name,
    Func<LauncherSettings, string> Read,
    Action<LauncherSettings, string> Write,
    LauncherHotkey? Fallback,
    string Purpose,
    string WhileHeld,
    string RetryLog)
{
    /// <summary>The launcher hotkey (<c>hotkey</c>), always set; Alt+Space when the text is unusable.</summary>
    public static readonly HotkeySpec Launcher = new("hotkey", s => s.Hotkey, (s, v) => s.Hotkey = v, LauncherHotkey.Default,
        "opens the launcher", " (PowerToys Run?). The launcher tries again every 5 s; GlazeLauncher.exe --toggle works meanwhile.",
        "another program owns it (PowerToys Run?). Retrying every 5 s; 'GlazeLauncher.exe --toggle' works meanwhile.");

    /// <summary>The cheat-sheet hotkey (<c>cheatSheetHotkey</c>): opens the launcher in Keys. Empty (the default) means none.</summary>
    public static readonly HotkeySpec Keys = new("keys hotkey", s => s.CheatSheetHotkey, (s, v) => s.CheatSheetHotkey = v, null,
        "opens the launcher in Keys (!)", ". The launcher tries again every 5 s; typing ! in the launcher works meanwhile.",
        "another program owns it. Retrying every 5 s.");

    public bool Optional => Fallback is null;
}

/// <summary>
/// Registers a launcher hotkey from <c>settings.json</c> (<see cref="HotkeySpec"/>: the launcher's own, or the optional
/// Keys one) on the launcher window and keeps it in step with the file. At start a key another program holds is retried
/// every 5 s (as Alt+Space always was, for PowerToys Run). A change from the settings window or a hand edit takes the new
/// key only if it can be registered; otherwise the old key stays and <see cref="Status"/> says why. UI thread only.
/// </summary>
internal sealed class HotkeyService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly IntPtr _hwnd;
    private readonly int _id;
    private readonly SettingsStore _settings;
    private readonly HotkeySpec _spec;
    private DispatcherTimer? _retry;
    private bool _suspended;

    public HotkeyService(IntPtr hwnd, int id, SettingsStore settings, Dispatcher dispatcher, HotkeySpec? spec = null)
    {
        _hwnd = hwnd;
        _id = id;
        _settings = settings;
        _spec = spec ?? HotkeySpec.Launcher;
        Current = _spec.Fallback;
        _settings.Changed += s => dispatcher.BeginInvoke(() => ApplyFromFile(_spec.Read(s), s));
    }

    /// <summary>The key (or the one it will be, once another program releases it); null when an optional key is off.</summary>
    public LauncherHotkey? Current { get; private set; }

    /// <summary><see cref="Current"/> as text; empty when off.</summary>
    public string Text => Current?.ToString() ?? "";

    public bool Registered { get; private set; }

    /// <summary>Why another key can't be this one (it's the other launcher hotkey), or null.</summary>
    public Func<LauncherHotkey, string?>? Conflict { get; set; }

    /// <summary>The other launcher hotkey's service, so a hand edit that swaps the two keys works (each would otherwise
    /// refuse the key the other still holds).</summary>
    public HotkeyService? Partner { get; set; }

    /// <summary>One line for the settings window: what the key does, or what went wrong.</summary>
    public string Status { get; private set; } = "";

    public event Action? StatusChanged;

    public void Start()
    {
        var text = _spec.Read(_settings.Current);
        string? note = null;
        LauncherHotkey hotkey;
        if (_spec.Optional && string.IsNullOrWhiteSpace(text))
        {
            Current = null;
            SetStatus(OffText);
            return;
        }
        bool usable = LauncherHotkey.TryParse(text, out hotkey, out var error);
        if (usable && Conflict?.Invoke(hotkey) is { } clash) (usable, error) = (false, clash);
        if (!usable)
        {
            if (_spec.Fallback is not { } fallback)
            {
                Log.Error($"{_spec.Name} \"{text}\" in settings.json can't be used ({error}); none registered");
                Current = null;
                SetStatus($"\"{text}\" in settings.json can't be used ({error}).");
                return;
            }
            Log.Error($"{_spec.Name} \"{text}\" in settings.json can't be used ({error}); using {fallback}");
            note = $"\"{text}\" in settings.json can't be used ({error}). ";
            hotkey = fallback;
        }
        Current = hotkey;
        if (Register(hotkey))
        {
            Log.Info($"{_spec.Name} {hotkey} registered");
            SetStatus(note + ActiveText);
            return;
        }
        Log.Error($"RegisterHotKey({hotkey}) failed, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}: {_spec.RetryLog}");
        StartRetry(note);
    }

    /// <summary>Makes <paramref name="next"/> the key and saves it, if Windows lets the launcher register it; null turns an
    /// optional key off. Otherwise the current key stays. <paramref name="message"/> is the outcome in words.</summary>
    public bool TryChange(LauncherHotkey? next, out string message)
    {
        if (next is null)
        {
            if (!_spec.Optional) { message = $"The {_spec.Name} can't be empty."; return false; }
            if (_spec.Read(_settings.Current).Length > 0 && !_settings.Update(s => _spec.Write(s, "")))
            {
                message = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
                SetStatus(message);
                return false;
            }
            StopRetry();
            Unregister();
            _suspended = false;
            if (Current is not null) Log.Info($"{_spec.Name} turned off (in the settings window)");
            Current = null;
            message = OffText;
            SetStatus(message);
            return true;
        }
        if (Conflict?.Invoke(next.Value) is { } clash)
        {
            Resume();
            message = $"{next} can't be used: {clash}.";
            SetStatus(message);
            return false;
        }

        StopRetry();
        Unregister();
        _suspended = false;
        if (Register(next.Value))
        {
            if (next.ToString() != _spec.Read(_settings.Current) && !_settings.Update(s => _spec.Write(s, next.ToString()!)))
            {
                Unregister();
                RegisterOrRetry(Current);
                message = "Not saved: settings.json has a JSON error. Fix it first (Edit settings.json ›).";
                SetStatus(message);
                return false;
            }
            Current = next;
            Log.Info($"{_spec.Name} {next} registered (changed in the settings window)");
            message = ActiveText;
            SetStatus(message);
            return true;
        }
        int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        Log.Info($"{_spec.Name} {next} refused, error {error}; keeping {Describe(Current)}");
        RegisterOrRetry(Current);
        message = $"{next} is taken by another program or by Windows.{StillText}";
        SetStatus(message);
        return false;
    }

    /// <summary>Releases the key while the settings window waits for new keys, so pressing the current one reaches it.</summary>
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

    private string ActiveText => $"{Current} {_spec.Purpose}.";

    private string OffText => "None set: type ! in the launcher, or Change… to pick a key.";

    /// <summary>" Alt+Space still opens the launcher." (empty when an optional key is off).</summary>
    private string StillText => Current is null ? "" : $" {Current} still {_spec.Purpose}.";

    private static string Describe(LauncherHotkey? hotkey) => hotkey?.ToString() ?? "none";

    /// <summary>A hand edit (or our own save, which changes nothing here). <paramref name="settings"/> is the whole new
    /// file, for the partner's new key.</summary>
    internal void ApplyFromFile(string text, LauncherSettings? settings = null)
    {
        if (_spec.Optional && string.IsNullOrWhiteSpace(text))
        {
            if (Current is null) return;
            StopRetry();
            Unregister();
            Current = null;
            Log.Info($"{_spec.Name} turned off (settings.json changed)");
            SetStatus(OffText);
            return;
        }
        if (!LauncherHotkey.TryParse(text, out var hotkey, out var error))
        {
            Log.Info($"{_spec.Name} \"{text}\" in settings.json can't be used ({error}); keeping {Describe(Current)}");
            SetStatus($"\"{text}\" in settings.json can't be used ({error}).{StillText}");
            return;
        }
        if (hotkey == Current) return;
        if (Partner is { } partner && partner.Current == hotkey && settings is not null && partner.MovesAwayIn(settings))
        {
            // A swap: the partner takes its new key when it applies the same edit; let go of this one for us now.
            partner.StopRetry();
            partner.Unregister();
        }
        else if (Conflict?.Invoke(hotkey) is { } clash)
        {
            Log.Info($"{_spec.Name} \"{text}\" in settings.json can't be used ({clash}); keeping {Describe(Current)}");
            SetStatus($"\"{text}\" in settings.json can't be used ({clash}).{StillText}");
            return;
        }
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
            Log.Info($"{_spec.Name} {hotkey} registered (settings.json changed)");
            SetStatus(ActiveText);
            return;
        }
        Log.Info($"{_spec.Name} {hotkey} from settings.json refused, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}; keeping {Describe(Current)}");
        RegisterOrRetry(Current);
        SetStatus($"{hotkey} (from settings.json) is taken by another program or by Windows.{StillText}");
    }

    /// <summary>This key changes (or goes) in <paramref name="settings"/>.</summary>
    private bool MovesAwayIn(LauncherSettings settings)
    {
        var text = _spec.Read(settings);
        if (_spec.Optional && string.IsNullOrWhiteSpace(text)) return Current is not null;
        return !LauncherHotkey.TryParse(text, out var next, out _) || next != Current;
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

    private void RegisterOrRetry(LauncherHotkey? hotkey)
    {
        if (hotkey is { } key && !Register(key)) StartRetry(null);
    }

    /// <summary>Takes the key as soon as the other program releases it, without a restart.</summary>
    private void StartRetry(string? note)
    {
        StopRetry();
        if (Current is not { } current) return;
        SetStatus($"{note}{current} is held by another program{_spec.WhileHeld}");
        _retry = new DispatcherTimer { Interval = RetryInterval };
        _retry.Tick += (_, _) =>
        {
            if (Current is not { } key || !Register(key)) return;
            StopRetry();
            Log.Info($"{_spec.Name} {key} registered (after retry)");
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