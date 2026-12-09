namespace GlazeLauncher.Tests;

/// <summary>Files the resident launcher writes for weeks: they must not grow without bound.</summary>
public sealed class HousekeepingTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void A_long_session_starts_a_new_log_past_the_size_limit()
    {
        var log = Paths.File("launcher.log");
        var limit = Log.MaxBytes;
        Log.MaxBytes = 8 * 1024; // a real-size log makes every append slow on a PC that scans files
        try
        {
            File.WriteAllText(log, new string('x', (int)Log.MaxBytes + 1024));

            for (int i = 0; i < 201; i++) Log.Info($"line {i}");

            Assert.True(File.Exists(log + ".1"));
            Assert.True(new FileInfo(log).Length < Log.MaxBytes);
        }
        finally
        {
            Log.MaxBytes = limit;
            File.Delete(log + ".1");
        }
    }

    [Fact]
    public void A_large_log_is_kept_as_the_previous_one_at_start()
    {
        var log = Paths.File("launcher.log");
        var limit = Log.MaxBytes;
        Log.MaxBytes = 8 * 1024;
        try
        {
            File.WriteAllText(log, "the crash" + new string('x', (int)Log.MaxBytes));

            Log.Init();

            Assert.False(File.Exists(log));
            Assert.StartsWith("the crash", File.ReadAllText(log + ".1"));
        }
        finally
        {
            Log.MaxBytes = limit;
            File.Delete(log + ".1");
        }
    }
}
