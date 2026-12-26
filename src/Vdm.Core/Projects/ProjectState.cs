using System.Globalization;
using System.Text.Json.Serialization;

namespace Vdm.Core.Projects;

/// <summary>What the last check of the online copy said.</summary>
public enum OnlineState
{
    /// <summary>Not asked yet.</summary>
    NotChecked,
    Found,
    /// <summary>The project has no address to push to.</summary>
    NoAddress,
    /// <summary>GitHub says that the repository isn't there (or this sign-in may not see it).</summary>
    NotFound,
    /// <summary>GitHub wants a sign-in that git doesn't have.</summary>
    SignIn,
    Problem,
}

/// <summary>From the most urgent to the least: the list is sorted by it.</summary>
public enum ProjectNeed { Problem, NotCommitted, NotPushed, NoOnlineCopy, NewerOnline, NotChecked, Clean, OtherBranch }

/// <summary>One line about a project, such as "3 files not committed".</summary>
public sealed record ProjectNote(ProjectNeed Need, string Text);

/// <summary>What git said about one project at one moment.</summary>
public sealed class ProjectState
{
    public string Branch { get; set; } = "";
    public string? Web { get; set; }
    public int Changed { get; set; }
    /// <summary>Commits of this branch that no online copy has.</summary>
    public int Unpushed { get; set; }
    /// <summary>The same for the other branches here: often old ones that were kept on purpose.</summary>
    public int UnpushedElsewhere { get; set; }
    public List<string> OtherBranches { get; set; } = new();
    /// <summary>Commits of this branch that are online and not here.</summary>
    public int Behind { get; set; }
    /// <summary>Work put aside with "git stash": it's never pushed.</summary>
    public int Stashed { get; set; }
    public OnlineState Online { get; set; }
    /// <summary>The last try had no connection: <see cref="Online"/> and <see cref="Behind"/> are from before.</summary>
    public bool Offline { get; set; }
    public bool NoCommits { get; set; }
    /// <summary>What most of its code is written in, such as "C#"; null when git knows no code files.</summary>
    public string? Language { get; set; }
    public string? Error { get; set; }
    public string? LastSubject { get; set; }
    public DateTimeOffset? LastDate { get; set; }
    public DateTimeOffset? OnlineCheckedAt { get; set; }

    [JsonIgnore]
    public IReadOnlyList<ProjectNote> Notes
    {
        get
        {
            var n = new List<ProjectNote>();
            if (Error != null) return new[] { new ProjectNote(ProjectNeed.Problem, Error) };
            if (Changed > 0) n.Add(new(ProjectNeed.NotCommitted, Count(Changed, "file") + " not committed"));
            if (NoCommits) n.Add(new(ProjectNeed.NotCommitted, "No commits yet"));
            bool online = Online is not (OnlineState.NoAddress or OnlineState.NotFound);
            if (online && Unpushed > 0) n.Add(new(ProjectNeed.NotPushed, Count(Unpushed, "commit") + " not pushed"));
            if (Online == OnlineState.NoAddress) n.Add(new(ProjectNeed.NoOnlineCopy, "No GitHub copy"));
            if (Online == OnlineState.NotFound) n.Add(new(ProjectNeed.NoOnlineCopy, "Not found on GitHub"));
            if (online && Behind > 0) n.Add(new(ProjectNeed.NewerOnline, $"GitHub has {Count(Behind, "newer commit")}"));
            if (Stashed > 0) n.Add(new(ProjectNeed.NotCommitted, Stashed == 1 ? "1 stash" : Stashed + " stashes"));
            if (Online == OnlineState.SignIn) n.Add(new(ProjectNeed.NotChecked, "GitHub sign-in needed"));
            if (Online == OnlineState.Problem) n.Add(new(ProjectNeed.NotChecked, "GitHub gave an error"));
            if (Online == OnlineState.NotChecked || Offline) n.Add(new(ProjectNeed.NotChecked, "GitHub not checked"));
            if (n.Count == 0) n.Add(new(ProjectNeed.Clean, "Clean, pushed"));
            if (online && UnpushedElsewhere > 0)
                n.Add(new(ProjectNeed.OtherBranch, $"{Count(UnpushedElsewhere, "commit")} only here, in {(OtherBranches.Count == 1 ? "branch " + OtherBranches[0] : OtherBranches.Count + " other branches")}"));
            return n;
        }
    }

    /// <summary>The most urgent note decides the place in the list.</summary>
    [JsonIgnore] public ProjectNeed Need => Notes.Min(n => n.Need);

    /// <summary>True when something exists only on this PC. "Not checked" alone isn't work to do.</summary>
    [JsonIgnore] public bool NeedsWork => Need < ProjectNeed.NotChecked;

    private static string Count(int n, string word) => n == 1 ? "1 " + word : $"{n} {word}s";
}

/// <summary>A changed file, or a file in a commit.</summary>
public sealed record FileChange(string Kind, string Path)
{
    /// <summary>The name before a rename.</summary>
    public string? OldPath { get; init; }
}

public sealed record CommitInfo(string Hash, DateTimeOffset Date, string Author, string Subject, bool Pushed)
{
    public string Short => Hash.Length > 7 ? Hash[..7] : Hash;
}

/// <summary>Reads a project with git.</summary>
public static class ProjectReader
{
    private static readonly TimeSpan Local = TimeSpan.FromSeconds(40), Online = TimeSpan.FromSeconds(30);

    /// <summary>The state from the files on this PC only. What GitHub said last time is kept from <paramref name="old"/>.</summary>
    public static async Task<ProjectState> ReadAsync(string folder, ProjectState? old, CancellationToken ct)
    {
        var s = new ProjectState { Online = old?.Online ?? OnlineState.NotChecked, OnlineCheckedAt = old?.OnlineCheckedAt, Offline = old?.Offline ?? false };
        if (!Directory.Exists(folder)) { s.Error = "The folder is not there"; return s; }
        var status = await Git.RunAsync(folder, Local, ct, "status", "--porcelain=v2", "--branch", "--show-stash", "--untracked-files=all", "-z").ConfigureAwait(false);
        if (!status.Ok) { s.Error = Explain(status.Error); return s; }
        ReadStatus(status.Out, s, null);

        var remote = await Git.RunAsync(folder, Local, ct, "remote", "get-url", await RemoteAsync(folder, ct).ConfigureAwait(false) ?? "origin").ConfigureAwait(false);
        if (!remote.Ok) { s.Online = OnlineState.NoAddress; s.OnlineCheckedAt = null; }
        else
        {
            s.Web = Git.WebAddress(remote.Out);
            if (s.Online == OnlineState.NoAddress || (old != null && old.Web != s.Web)) s.Online = OnlineState.NotChecked;
        }

        var last = await Git.RunAsync(folder, Local, ct, "log", "-1", "--format=%cI%x1f%s").ConfigureAwait(false);
        if (last.Ok && last.Out.Trim().Split('\x1f', 2) is { Length: 2 } l)
        {
            if (DateTimeOffset.TryParse(l[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) s.LastDate = d;
            s.LastSubject = l[1];
        }
        else s.NoCommits = true;
        var unpushed = await Git.RunAsync(folder, Local, ct, "rev-list", "--count", "HEAD", "--not", "--remotes").ConfigureAwait(false);
        if (unpushed.Ok && int.TryParse(unpushed.Out.Trim(), out int count)) s.Unpushed = count;
        s.Language = await LanguageAsync(folder, ct).ConfigureAwait(false);
        // %S: the branch through which git reached the commit
        var others = await Git.RunAsync(folder, Local, ct, "log", "--branches", "--format=%S", "--not", "HEAD", "--remotes").ConfigureAwait(false);
        if (others.Ok && !s.NoCommits)
        {
            var names = others.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            s.UnpushedElsewhere = names.Length;
            s.OtherBranches = names.Distinct().Select(b => b.StartsWith("refs/heads/", StringComparison.Ordinal) ? b["refs/heads/".Length..] : b).ToList();
        }
        return s;
    }

    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#", [".php"] = "PHP", [".js"] = "JS", [".mjs"] = "JS", [".ts"] = "TS", [".tsx"] = "TS", [".jsx"] = "JS", [".py"] = "PY", [".java"] = "Java", [".kt"] = "KT",
        [".bas"] = "VB", [".frm"] = "VB", [".cls"] = "VB", [".vb"] = "VB", [".ps1"] = "PS", [".psm1"] = "PS", [".cpp"] = "C++", [".c"] = "C", [".go"] = "GO", [".rs"] = "RS",
        [".html"] = "WEB", [".htm"] = "WEB", [".css"] = "WEB", [".sql"] = "SQL", [".rpt"] = "RPT", [".exe"] = "EXE",
    };

    /// <summary>The language with the most files. Libraries kept in the project would win too easily, so they don't count.</summary>
    private static async Task<string?> LanguageAsync(string folder, CancellationToken ct)
    {
        var files = await Git.RunAsync(folder, Local, ct, "ls-files", "-z").ConfigureAwait(false);
        return !files.Ok ? null : files.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(f => !f.Contains(".min.", StringComparison.OrdinalIgnoreCase) && !f.Split('/').SkipLast(1).Any(d => d is "vendor" or "node_modules" or "lib" or "libs" or "assets" or "dist"))
            .Select(f => Languages.GetValueOrDefault(Path.GetExtension(f))).Where(l => l != null).GroupBy(l => l)
            .OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
    }

    /// <summary>Asks GitHub, then reads the project again.</summary>
    public static async Task<ProjectState> CheckOnlineAsync(string folder, ProjectState? old, CancellationToken ct)
    {
        var s = await ReadAsync(folder, old, ct).ConfigureAwait(false);
        if (s.Error != null || s.Online == OnlineState.NoAddress) return s;
        var remote = await RemoteAsync(folder, ct).ConfigureAwait(false) ?? "origin";
        var fetch = await Git.RunAsync(folder, Online, ct, "-c", $"remote.{remote}.followRemoteHEAD=never", "fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--no-write-fetch-head", remote).ConfigureAwait(false);
        var online = fetch.Ok ? OnlineState.Found : WhyNot(fetch.Error);
        s.Offline = online == OnlineState.NotChecked;
        if (s.Offline) return s; // what GitHub said last time still counts
        if (fetch.Ok) s = await ReadAsync(folder, s, ct).ConfigureAwait(false);
        s.Online = online;
        s.OnlineCheckedAt = DateTimeOffset.Now;
        return s;
    }

    /// <summary>The remote of the current branch, else "origin", else the first one.</summary>
    internal static async Task<string?> RemoteAsync(string folder, CancellationToken ct)
    {
        var all = (await Git.RunAsync(folder, Local, ct, "remote").ConfigureAwait(false)).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (all.Length <= 1) return all.FirstOrDefault();
        var up = await Git.RunAsync(folder, Local, ct, "rev-parse", "--abbrev-ref", "@{upstream}").ConfigureAwait(false);
        return (up.Ok ? all.OrderByDescending(r => r.Length).FirstOrDefault(r => up.Out.StartsWith(r + "/", StringComparison.Ordinal)) : null)
               ?? (all.Contains("origin") ? "origin" : all[0]);
    }

    private static OnlineState WhyNot(string error)
    {
        bool Has(params string[] words) => words.Any(w => error.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Has("could not resolve", "failed to connect", "couldn't connect", "timed out", "unable to access", "network is unreachable", "connection was reset")
            && !Has("error: 403", "error: 404", "error: 401")) return OnlineState.NotChecked;
        if (Has("repository not found", "not found", "does not exist", "does not appear to be a git repository", "error: 404")) return OnlineState.NotFound;
        if (Has("authentication failed", "could not read username", "could not read password", "permission denied", "terminal prompts disabled", "error: 401", "error: 403")) return OnlineState.SignIn;
        return OnlineState.Problem;
    }

    private static string Explain(string error)
    {
        if (error.Contains("dubious ownership", StringComparison.OrdinalIgnoreCase)) return "Git doesn't trust this folder (another owner)";
        if (error.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)) return "Not a git project any more";
        var line = error.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "Git gave an error";
        return line.Length > 120 ? line[..120] + "…" : line;
    }

    /// <summary>Reads "git status --porcelain=v2 --branch --show-stash -z". Changed files go into <paramref name="files"/> when given.</summary>
    private static void ReadStatus(string text, ProjectState s, List<FileChange>? files)
    {
        var parts = text.Split('\0');
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length == 0) continue;
            if (p[0] == '#')
            {
                var w = p.Split(' ');
                if (p.StartsWith("# branch.head ", StringComparison.Ordinal)) s.Branch = p["# branch.head ".Length..];
                else if (p.StartsWith("# branch.ab ", StringComparison.Ordinal) && w.Length == 4 && int.TryParse(w[3], out int behind)) s.Behind = Math.Abs(behind);
                else if (p.StartsWith("# stash ", StringComparison.Ordinal) && int.TryParse(w[2], out int stash)) s.Stashed = stash;
                continue;
            }
            s.Changed++;
            // "1 XY sub mH mI mW hH hI path", "2 … Xscore path" + NUL + old path, "u XY sub m1 m2 m3 mW h1 h2 h3 path", "? path"
            int fields = p[0] switch { '1' => 8, '2' => 9, 'u' => 10, _ => 1 };
            var cut = p.Split(' ', fields + 1);
            var path = cut.Length > fields ? cut[fields] : p;
            var kind = p[0] switch { '?' => "New", 'u' => "Conflict", '2' => "Renamed", _ => cut.Length > 1 ? Kind(cut[1]) : "Changed" };
            var old = p[0] == '2' && ++i < parts.Length ? parts[i] : null;
            files?.Add(new FileChange(kind, path) { OldPath = old });
        }
    }

    private static string Kind(string letters) =>
        letters.Contains('D') ? "Deleted" : letters.Contains('A') ? "New" : letters.Contains('R') ? "Renamed" : letters.Contains('C') ? "Copied" : "Changed";

    public static async Task<IReadOnlyList<FileChange>> ChangedFilesAsync(string folder, CancellationToken ct)
    {
        var o = await Git.RunAsync(folder, Local, ct, "status", "--porcelain=v2", "--untracked-files=all", "-z").ConfigureAwait(false);
        if (!o.Ok) throw new InvalidOperationException(Explain(o.Error));
        var files = new List<FileChange>();
        ReadStatus(o.Out, new ProjectState(), files);
        return files;
    }

    /// <summary>The history of the current branch, newest first.</summary>
    public static async Task<IReadOnlyList<CommitInfo>> HistoryAsync(string folder, int skip, int take, CancellationToken ct)
    {
        var log = await Git.RunAsync(folder, Local, ct, "log", "-n", take.ToString(CultureInfo.InvariantCulture), "--skip=" + skip.ToString(CultureInfo.InvariantCulture),
            "-z", "--format=%H%x1f%cI%x1f%an%x1f%s").ConfigureAwait(false);
        if (!log.Ok)
            return log.Error.Contains("does not have any commits", StringComparison.OrdinalIgnoreCase) ? Array.Empty<CommitInfo>() : throw new InvalidOperationException(Explain(log.Error));
        var here = await Git.RunAsync(folder, Local, ct, "rev-list", "HEAD", "--not", "--remotes").ConfigureAwait(false);
        var unpushed = here.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        return log.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim('\n').Split('\x1f', 4)).Where(f => f.Length == 4)
            .Select(f => new CommitInfo(f[0], DateTimeOffset.Parse(f[1], CultureInfo.InvariantCulture), f[2], f[3], !unpushed.Contains(f[0]))).ToList();
    }

    /// <summary>The files of one commit. A merge shows what it brought into the branch.</summary>
    public static async Task<IReadOnlyList<FileChange>> CommitFilesAsync(string folder, string hash, CancellationToken ct)
    {
        if (hash.Length is < 7 or > 64 || !hash.All(Uri.IsHexDigit)) throw new ArgumentException("Not a commit", nameof(hash));
        var o = await Git.RunAsync(folder, Local, ct, "diff-tree", "--root", "-r", "-m", "--first-parent", "--no-commit-id", "--name-status", "--no-renames", "-z", hash).ConfigureAwait(false);
        if (!o.Ok) throw new InvalidOperationException(Explain(o.Error));
        var p = o.Out.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<FileChange>();
        for (int i = 0; i + 1 < p.Length; i += 2) files.Add(new FileChange(Kind(p[i]), p[i + 1]));
        return files;
    }
}
