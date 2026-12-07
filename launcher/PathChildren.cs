namespace GlazeLauncher;

/// <summary>An item in a folder, for completing a typed path.</summary>
internal sealed record PathChild(string Name, string Path, bool Folder, bool Hidden);

/// <summary>
/// A folder's items for completing typed paths (<c>C:\Win</c> → Windows), answered from a cache and read in the
/// background, never on the caller's (UI) thread. Local folders come from GlazeIndex's listing; a folder it can't list (a
/// network share, a removable drive, the index not running) is read directly, a network one on a thread of its own so an
/// unreachable server holds back nothing. <see cref="Changed"/> fires (on a background thread) when a listing arrives.
/// </summary>
internal sealed class PathChildren(IndexClient? index, Func<string, IReadOnlyList<PathChild>>? direct = null, Func<string, bool>? isNetwork = null)
{
    public const int Limit = 2000;
    private const int MaxFolders = 32;
    /// <summary>How long a listing is used before it's read again (still answered from the cache meanwhile).</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    private readonly Func<string, IReadOnlyList<PathChild>> _direct = direct ?? ReadDirect;
    private readonly Func<string, bool> _isNetwork = isNetwork ?? NetworkPath.Is;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (IReadOnlyList<PathChild> Items, DateTime At)> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);

    internal Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    public event Action? Changed;

    /// <summary>The folder's items (folders first, then by name), or null while they're being read. Never blocks.</summary>
    public IReadOnlyList<PathChild>? Get(string folder)
    {
        // "C:\Windows\" and "C:\Windows" are one listing; a drive root keeps its backslash.
        if (folder.Length > 3) folder = folder.TrimEnd('\\');
        lock (_gate)
        {
            bool known = _known.TryGetValue(folder, out var entry);
            if ((!known || Clock() - entry.At > Fresh) && _loading.Add(folder))
            {
                bool network = _isNetwork(folder);
                var options = network ? TaskCreationOptions.LongRunning : TaskCreationOptions.None;
                Task.Factory.StartNew(() => LoadAsync(folder, network), CancellationToken.None, options, TaskScheduler.Default).Unwrap();
            }
            return known ? entry.Items : null;
        }
    }

    private async Task LoadAsync(string folder, bool network)
    {
        IReadOnlyList<PathChild> items = [];
        try
        {
            IndexListing? listing = null;
            if (!network && index is not null)
            {
                try { listing = await index.ChildrenAsync(folder, "name", Limit).ConfigureAwait(false); }
                catch (Exception e) { Log.Error("path completion listing", e); }
            }
            items = listing is { Error: null }
                ? listing.Items.Select(h => new PathChild(h.Name, h.Path, h.Folder, h.Hidden)).ToList()
                : _direct(folder);
            items = items.OrderBy(c => !c.Folder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException)
        {
            items = [];
        }
        catch (Exception e)
        {
            Log.Error("path completion", e);
            items = [];
        }
        lock (_gate)
        {
            _loading.Remove(folder);
            if (!_known.ContainsKey(folder) && _known.Count >= MaxFolders) _known.Clear();
            _known[folder] = (items, Clock());
        }
        Changed?.Invoke();
    }

    private static IReadOnlyList<PathChild> ReadDirect(string folder)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        var list = new List<PathChild>();
        foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            bool hidden = (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
            list.Add(new PathChild(info.Name, info.FullName, info is DirectoryInfo, hidden));
            if (list.Count >= Limit) break;
        }
        return list;
    }
}
