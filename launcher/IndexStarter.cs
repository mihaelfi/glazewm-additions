using System.Diagnostics;
using System.IO.Pipes;

namespace GlazeLauncher;

/// <summary>
/// Starts GlazeIndex (<c>GlazeIndex.exe --user</c>, no admin) when it can't be reached, so file search survives a log-off
/// or a killed process without a logon task. Off with <c>fileIndex.autoStart</c>. At most one attempt a minute; the start
/// itself is a ShellExecute (no inherited handles), and GlazeIndex relaunches itself detached and refuses to run twice
/// (or when something else already serves its pipe).
/// </summary>
internal static class IndexStarter
{
    public const string ExeName = "GlazeIndex.exe";
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(1);

    private static readonly object Gate = new();
    private static Func<FileIndexSettings>? _settings;
    private static DateTime _lastAttempt = DateTime.MinValue;
    private static string? _loggedProblem;

    /// <summary>Test seams.</summary>
    internal static Func<string, bool> FileExists { get; set; } = File.Exists;
    internal static Action<string> Start { get; set; } = exe =>
        Process.Start(new ProcessStartInfo(exe, "--user")
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        })?.Dispose();
    internal static Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    public static void Configure(Func<FileIndexSettings> settings) => _settings = settings;

    /// <summary>The exe to start: the setting, then next to the launcher, then %LOCALAPPDATA%\Programs\GlazeIndex.</summary>
    public static IEnumerable<string> Candidates(FileIndexSettings settings)
    {
        if (settings.ExePath is { } configured) { yield return configured; yield break; }
        yield return Path.Combine(AppContext.BaseDirectory, ExeName);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GlazeIndex", ExeName);
    }

    /// <summary>Called when a request found GlazeIndex unreachable. Returns whether a start was attempted.</summary>
    public static bool OnUnreachable()
    {
        var settings = _settings?.Invoke();
        if (settings is null || !settings.AutoStart) return false;
        lock (Gate)
        {
            var now = Now();
            if (now - _lastAttempt < MinInterval) return false;
            _lastAttempt = now;
        }
        try
        {
            var exe = Candidates(settings).FirstOrDefault(FileExists);
            if (exe is null)
            {
                LogOnce($"can't start GlazeIndex: {ExeName} not found ({string.Join(", ", Candidates(settings))}); set fileIndex.exePath");
                return false;
            }
            Start(exe);
            _loggedProblem = null;
            Log.Info($"GlazeIndex wasn't running; started {exe} --user");
            return true;
        }
        catch (Exception e)
        {
            LogOnce($"can't start GlazeIndex: {e.Message}");
            return false;
        }
    }

    /// <summary>"Start file search" from the results: starts GlazeIndex now, whatever <c>fileIndex.autoStart</c> says and
    /// however recent the last attempt. Returns whether it was started.</summary>
    public static bool StartNow()
    {
        var settings = _settings?.Invoke() ?? new FileIndexSettings();
        try
        {
            if (Candidates(settings).FirstOrDefault(FileExists) is not { } exe)
            {
                LogOnce($"can't start GlazeIndex: {ExeName} not found ({string.Join(", ", Candidates(settings))}); set fileIndex.exePath");
                ActionOutcome.Fail();
                return false;
            }
            lock (Gate) _lastAttempt = Now();
            Start(exe);
            Log.Info($"GlazeIndex started from the launcher: {exe} --user");
            return true;
        }
        catch (Exception e)
        {
            LogOnce($"can't start GlazeIndex: {e.Message}");
            ActionOutcome.Fail();
            return false;
        }
    }

    /// <summary>At launcher start: if GlazeIndex doesn't answer within a moment, start it (background thread).</summary>
    public static void EnsureRunningSoon() => Background.Run("index: start check", async () =>
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "GlazeIndex", PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(300);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            OnUnreachable();
        }
    });

    private static void LogOnce(string message)
    {
        if (_loggedProblem == message) return;
        _loggedProblem = message;
        Log.Info(message);
    }

    /// <summary>For tests.</summary>
    internal static void Reset()
    {
        _lastAttempt = DateTime.MinValue;
        _loggedProblem = null;
        _settings = null;
    }
}
