using System.Runtime.InteropServices;

namespace GlazeLauncher;

internal sealed partial class PluginHost
{
    // ---- stdio plugins and the manifest folder ----

    /// <summary>A stdio plugin is about to be needed: start it if it isn't running (and note the use, for the idle stop).</summary>
    public void Touch(string pluginId)
    {
        PluginRunner? runner;
        lock (_gate) runner = _entries.GetValueOrDefault(pluginId)?.Runner;
        if (runner is null) return;
        runner.LastUse = DateTime.UtcNow;
        if (!runner.IsRunning && IsEnabled(pluginId)) runner.Start();
    }

    private void StopIdleRunners()
    {
        List<PluginRunner> runners;
        lock (_gate) runners = _entries.Values.Select(e => e.Runner).OfType<PluginRunner>().ToList();
        foreach (var runner in runners)
            if (!runner.Manifest.Resident && runner.IsRunning && DateTime.UtcNow - runner.LastUse > TimeSpan.FromSeconds(runner.Manifest.IdleSeconds))
                runner.Stop($"idle for {runner.Manifest.IdleSeconds} s");
    }

    private void WatchManifests()
    {
        try
        {
            Directory.CreateDirectory(_manifestDir!);
            _rescan = new Timer(_ => ScanManifests(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(_manifestDir!)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
            };
            FileSystemEventHandler changed = (_, e) => { if (e.FullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Directory.Exists(e.FullPath) || !File.Exists(e.FullPath)) _rescan.Change(500, Timeout.Infinite); };
            _watcher.Changed += changed;
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (_, _) => _rescan.Change(500, Timeout.Infinite);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Error("plugins: watching the manifest folder", e); }
    }

    /// <summary>Reads <c>plugins\*.json</c> and <c>plugins\*\plugin.json</c>: adds, changes (restarting a running process)
    /// and removes stdio plugins. A broken manifest keeps its last good version.</summary>
    internal void ScanManifests()
    {
        if (_manifestDir is null || !Directory.Exists(_manifestDir)) return;
        var files = new List<string>();
        try
        {
            files.AddRange(Directory.EnumerateFiles(_manifestDir, "*.json"));
            foreach (var dir in Directory.EnumerateDirectories(_manifestDir))
                if (File.Exists(Path.Combine(dir, "plugin.json"))) files.Add(Path.Combine(dir, "plugin.json"));
        }
        catch (Exception e) { Log.Error("plugins: reading the manifest folder", e); return; }

        var toStop = new List<PluginRunner>();
        var toStart = new List<PluginRunner>();
        bool changed = false;
        lock (_gate)
        {
            var found = new Dictionary<string, PluginManifest>(StringComparer.Ordinal);
            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception) { if (_manifestFiles.TryGetValue(file, out var last)) found.TryAdd(last.Manifest.Declaration.Id, last.Manifest); continue; }
                PluginManifest? manifest;
                if (_manifestFiles.TryGetValue(file, out var known) && known.Text == text) manifest = known.Manifest;
                else
                {
                    var problems = new PluginProblems();
                    manifest = PluginParser.ParseManifest(file, text, problems);
                    if (manifest is null)
                    {
                        var error = $"{Path.GetFileName(file)}: {string.Join("; ", problems.Errors.Take(3))}";
                        Log.Info($"plugins: manifest {file} refused: {string.Join("; ", problems.Errors)}");
                        if (_manifestFiles.TryGetValue(file, out var good))
                        {
                            manifest = good.Manifest;
                            Entry(manifest.Declaration.Id).ManifestError = error + " (the last good version is in use)";
                        }
                        else { _brokenManifests[file] = error; changed = true; continue; }
                    }
                    else
                    {
                        _manifestFiles[file] = (text, manifest);
                        if (problems.Warnings.Count > 0) Log.Info($"plugins: manifest {file}: {string.Join("; ", problems.Warnings)}");
                        Entry(manifest.Declaration.Id).ManifestError = null;
                    }
                }
                _brokenManifests.Remove(file);
                if (!found.TryAdd(manifest.Declaration.Id, manifest))
                    Log.Info($"plugins: {file} has the same id as another manifest ({manifest.Declaration.Id}); ignored");
            }
            foreach (var file in _manifestFiles.Keys.Where(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList()) _manifestFiles.Remove(file);
            foreach (var file in _brokenManifests.Keys.Where(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList()) { _brokenManifests.Remove(file); changed = true; }

            foreach (var entry in _entries.Values.ToList())
            {
                found.TryGetValue(entry.Id, out var manifest);
                if (ReferenceEquals(manifest, entry.Manifest)) continue;
                changed = true;
                var old = entry.Runner;
                if (old is not null) { toStop.Add(old); entry.Runner = null; }
                entry.Manifest = manifest;
                if (manifest is not null)
                {
                    entry.Runner = new PluginRunner(this, manifest);
                    Log.Info($"plugins: manifest {manifest.File} ({manifest.Declaration.Id}) {(old is null ? "added" : "changed")}");
                    if (manifest.Resident || old?.IsRunning == true) toStart.Add(entry.Runner);
                }
                else Log.Info($"plugins: manifest for {entry.Id} removed");
            }
            foreach (var (id, manifest) in found)
            {
                if (_entries.ContainsKey(id)) continue;
                var entry = Entry(id);
                entry.Manifest = manifest;
                entry.Runner = new PluginRunner(this, manifest);
                Log.Info($"plugins: manifest {manifest.File} ({id}) added");
                if (manifest.Resident) toStart.Add(entry.Runner);
                changed = true;
            }
            foreach (var entry in _entries.Values.Where(e => e.Manifest is null && e.Instances.Count == 0 && e.Runner is null).ToList())
                _entries.Remove(entry.Id);
        }
        foreach (var runner in toStop) runner.Stop("its manifest changed");
        foreach (var runner in toStart) if (IsEnabled(runner.Manifest.Declaration.Id)) runner.Start();
        if (!changed) return;
        RebuildProviders();
        PluginsChanged?.Invoke();
    }

    /// <summary>Called by a runner whose process ended without being asked to.</summary>
    internal void RunnerChanged() => PluginsChanged?.Invoke();

    /// <summary>A query search got its answer.</summary>
    internal void RaiseResultsChanged() => ResultsChanged?.Invoke();

    // ---- one stdio plugin's process ----

    internal sealed class PluginRunner(PluginHost host, PluginManifest manifest)
    {
        private readonly Lock _gate = new();
        private System.Diagnostics.Process? _process;
        private PluginConnection? _connection;
        private readonly List<DateTime> _crashes = [];
        private bool _stopping;
        private int _stderrLines;
        private DateTime _stderrWindow;

        public PluginManifest Manifest => manifest;
        public DateTime LastUse { get; set; } = DateTime.UtcNow;
        public bool StoppedForCrashes { get; private set; }
        public bool IsRunning { get { lock (_gate) return _process is { HasExited: false }; } }

        public void ResetCrashes()
        {
            lock (_gate) { _crashes.Clear(); StoppedForCrashes = false; }
        }

        public void Start()
        {
            lock (_gate)
            {
                if (_process is { HasExited: false } || StoppedForCrashes) return;
                _stopping = false;
                var info = new System.Diagnostics.ProcessStartInfo(manifest.Command)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = manifest.WorkingDirectory,
                    StandardErrorEncoding = System.Text.Encoding.UTF8,
                };
                foreach (var arg in manifest.Args) info.ArgumentList.Add(arg);
                foreach (var (name, value) in manifest.Environment) info.Environment[name] = value;
                System.Diagnostics.Process process;
                try { process = System.Diagnostics.Process.Start(info)!; }
                catch (Exception e)
                {
                    Log.Info($"plugin {manifest.Declaration.Id}: can't start {manifest.Command}: {e.Message}");
                    lock (host._gate) host.Entry(manifest.Declaration.Id).LastProblem = $"can't start {Path.GetFileName(manifest.Command)}: {e.Message}";
                    RecordCrash();
                    host.RunnerChanged();
                    return;
                }
                JobObject.Add(process);
                _process = process;
                process.EnableRaisingEvents = true;
                process.ErrorDataReceived += (_, e) => Stderr(e.Data);
                process.BeginErrorReadLine();
                process.Exited += (_, _) => Exited(process);
                var connection = _connection = new PluginConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream,
                    $"stdio {manifest.Declaration.Id}");
                Log.Info($"plugin {manifest.Declaration.Id}: started {Path.GetFileName(manifest.Command)} (pid {process.Id})");
                LastUse = DateTime.UtcNow;
                host.Attach(connection, manifest, process.Id);
            }
        }

        private void Stderr(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            var now = DateTime.UtcNow;
            if (now - _stderrWindow > TimeSpan.FromMinutes(1)) { _stderrWindow = now; _stderrLines = 0; }
            if (++_stderrLines <= LogLinesPerMinute) Log.Info($"plugin {manifest.Declaration.Id} (stderr): {PluginParser.Cut(line, 1000)}");
        }

        private void Exited(System.Diagnostics.Process process)
        {
            bool expected;
            lock (_gate)
            {
                if (!ReferenceEquals(process, _process)) return;
                expected = _stopping;
                _process = null;
            }
            _connection?.Close(expected ? null : $"its process exited (code {SafeExitCode(process)})");
            if (expected) return;
            RecordCrash();
            host.RunnerChanged();
        }

        private void RecordCrash()
        {
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                _crashes.Add(now);
                _crashes.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
                if (_crashes.Count >= 3 && !StoppedForCrashes)
                {
                    StoppedForCrashes = true;
                    Log.Info($"plugin {manifest.Declaration.Id}: 3 unexpected exits within 10 minutes; not started again until its manifest changes or it's switched off and on");
                }
            }
        }

        private static string SafeExitCode(System.Diagnostics.Process p)
        {
            try { return p.ExitCode.ToString(); } catch (Exception) { return "?"; }
        }

        /// <summary>Asks it to finish (<c>shutdown</c>, then <c>exit</c>), and ends the process if it doesn't.</summary>
        public void Stop(string why, bool quick = false)
        {
            System.Diagnostics.Process? process;
            PluginConnection? connection;
            lock (_gate)
            {
                process = _process;
                connection = _connection;
                if (process is null) return;
                _stopping = true;
            }
            Log.Info($"plugin {manifest.Declaration.Id}: stopping ({why})");
            if (quick)
            {
                connection?.Notify("exit", null);
                Kill(process, TimeSpan.FromMilliseconds(200));
                return;
            }
            Background.Run("plugin stop", async () =>
            {
                if (connection is { IsClosed: false })
                {
                    try { await connection.RequestAsync("shutdown", null, TimeSpan.FromSeconds(2)); }
                    catch (Exception) { /* ending it anyway */ }
                    connection.Notify("exit", null);
                }
                Kill(process, TimeSpan.FromSeconds(2));
            });
        }

        private static void Kill(System.Diagnostics.Process process, TimeSpan grace)
        {
            try
            {
                if (!process.WaitForExit(grace)) process.Kill(entireProcessTree: true);
            }
            catch (Exception) { /* already gone */ }
        }
    }
}

/// <summary>A job object that ends the stdio plugins with the launcher (even when it's killed). Processes they start
/// themselves (an editor they open) break away and stay.</summary>
internal static class JobObject
{
    private static readonly Lazy<IntPtr> Handle = new(Create);

    public static void Add(System.Diagnostics.Process process)
    {
        try
        {
            if (Handle.Value != IntPtr.Zero) AssignProcessToJobObject(Handle.Value, process.Handle);
        }
        catch (Exception e) { Log.Info($"plugins: job object: {e.Message}"); }
    }

    private static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK;
        if (!SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            Log.Info($"plugins: job object limits failed ({Marshal.GetLastWin32Error()})");
        return job;
    }

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000, JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
