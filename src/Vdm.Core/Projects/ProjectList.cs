using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vdm.Core.Projects;

/// <summary>One git project of the user.</summary>
public sealed class Project
{
    public string Path { get; set; } = "";
    /// <summary>The user's own name for it. The folder keeps its name.</summary>
    public string? Label { get; set; }
    public bool Hidden { get; set; }
    public ProjectState? State { get; set; }

    [JsonIgnore]
    public string Name
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Label)) return Label;
            var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path));
            return string.IsNullOrEmpty(name) ? Path : name;
        }
    }
}

/// <summary>What a search of the drives found.</summary>
/// <param name="Unreadable">Drives and folders that couldn't be read: nothing is known about projects in them.</param>
public sealed record ScanResult(IReadOnlyList<string> Found, IReadOnlyList<string> Unreadable);

public static class ProjectScanner
{
    // Tools fill these with other people's code; a git folder in there isn't a project of the user.
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "vendor", ".venv", "venv", "__pycache__", ".gradle", "obj", "$RECYCLE.BIN", "System Volume Information", ".git",
    };

    /// <summary>Finds every folder with a .git folder, also a project inside a project. Links are not followed.</summary>
    public static ScanResult Scan(IEnumerable<string> roots, CancellationToken ct, Action<string>? progress = null)
    {
        var found = new List<string>();
        var bad = new List<string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) { bad.Add(root); continue; }
            progress?.Invoke(root);
            var todo = new Stack<string>();
            todo.Push(root);
            while (todo.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = todo.Pop();
                try
                {
                    foreach (var d in new DirectoryInfo(dir).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
                    {
                        if (d.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) { if (File.Exists(System.IO.Path.Combine(d.FullName, "HEAD"))) found.Add(dir); }
                        else if (!Skip.Contains(d.Name)) todo.Push(d.FullName);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { bad.Add(dir); }
            }
        }
        return new ScanResult(found.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), bad);
    }
}

/// <summary>The saved list of projects (projects.json), and the folders they are looked for in.</summary>
public sealed class ProjectList
{
    public sealed class Saved
    {
        public List<string> Roots { get; set; } = new();
        public List<Project> Projects { get; set; } = new();
        public DateTimeOffset? ScannedAt { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    private readonly object _gate = new();
    private Saved _data = new();

    public ProjectList(string path)
    {
        _path = path;
        try { if (File.Exists(path)) _data = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json) ?? new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { /* the list is found again by a scan */ }
        _data.Roots ??= new();
        _data.Projects = (_data.Projects ?? new()).Where(p => !string.IsNullOrWhiteSpace(p?.Path)).ToList();
    }

    public IReadOnlyList<Project> Projects { get { lock (_gate) return _data.Projects.ToList(); } }
    public IReadOnlyList<string> Roots { get { lock (_gate) return _data.Roots.ToList(); } }
    public DateTimeOffset? ScannedAt { get { lock (_gate) return _data.ScannedAt; } }

    public void SetRoots(IEnumerable<string> roots)
    {
        lock (_gate) _data.Roots = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Save();
    }

    public void SetHidden(Project p, bool hidden) { lock (_gate) p.Hidden = hidden; Save(); }

    public void SetLabel(Project p, string? label) { lock (_gate) p.Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(); Save(); }

    public void SetState(Project p, ProjectState state) { lock (_gate) p.State = state; }

    /// <summary>
    /// Takes over a search: adds new projects, and drops those that are really gone. A project in a place that
    /// couldn't be read stays, because an unplugged drive doesn't mean its projects were deleted.
    /// </summary>
    public (IReadOnlyList<Project> Added, IReadOnlyList<Project> Removed) Apply(ScanResult scan)
    {
        List<Project> added, removed;
        lock (_gate)
        {
            var known = _data.Projects.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
            var found = scan.Found.ToHashSet(StringComparer.OrdinalIgnoreCase);
            added = scan.Found.Where(f => !known.ContainsKey(f)).Select(f => new Project { Path = f }).ToList();
            removed = _data.Projects.Where(p => !found.Contains(p.Path) && !scan.Unreadable.Any(u => IsInside(p.Path, u))
                                                && !(Directory.Exists(System.IO.Path.Combine(p.Path, ".git")) && _data.Roots.Any(r => IsInside(p.Path, r)))).ToList();
            _data.Projects = _data.Projects.Except(removed).Concat(added).ToList();
            _data.ScannedAt = DateTimeOffset.Now;
        }
        Save();
        return (added, removed);
    }

    internal static bool IsInside(string path, string folder)
    {
        folder = System.IO.Path.TrimEndingDirectorySeparator(folder);
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
               (path.Length == folder.Length || path[folder.Length] is '\\' or '/' || folder.EndsWith('\\') || folder.EndsWith('/'));
    }

    public void Save()
    {
        lock (_gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_data, Json));
        }
    }

    /// <summary>Reads one project again, after something was done with it.</summary>
    public async Task RefreshOneAsync(Project p, bool online, CancellationToken ct)
    {
        SetState(p, online ? await ProjectReader.CheckOnlineAsync(p.Path, p.State, ct).ConfigureAwait(false) : await ProjectReader.ReadAsync(p.Path, p.State, ct).ConfigureAwait(false));
        Save();
    }

    /// <summary>
    /// Reads all projects, a few at a time: first what this PC knows (quick), then GitHub.
    /// <paramref name="changed"/> is called on a background thread after each project.
    /// </summary>
    public async Task RefreshAsync(bool online, Action<Project>? changed, CancellationToken ct)
    {
        var all = Projects.Where(p => !p.Hidden).ToList();
        async Task Pass(Func<Project, Task<ProjectState>> read)
        {
            await Parallel.ForEachAsync(all, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (p, _) =>
            {
                ProjectState s;
                try { s = await read(p).ConfigureAwait(false); }
                catch (System.ComponentModel.Win32Exception) { s = new ProjectState { Error = "Git is not installed on this PC" }; }
                SetState(p, s);
                changed?.Invoke(p);
            }).ConfigureAwait(false);
        }
        try
        {
            await Pass(p => ProjectReader.ReadAsync(p.Path, p.State, ct)).ConfigureAwait(false);
            if (online) await Pass(p => ProjectReader.CheckOnlineAsync(p.Path, p.State, ct)).ConfigureAwait(false);
        }
        finally { Save(); }
    }
}
