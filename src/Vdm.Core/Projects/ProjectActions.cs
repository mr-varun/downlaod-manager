using System.Globalization;

namespace Vdm.Core.Projects;

/// <summary>How a commit or push ended, with git's own words when it failed.</summary>
public sealed record ActionResult(bool Ok, string Text);

/// <summary>
/// Commit and push, only on the user's button. The project's own checks (pre-commit) always run, and nothing is
/// ever forced: when GitHub has newer commits the push stops.
/// </summary>
public static class ProjectActions
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(10); // checks of a big project, or a slow upload

    private static readonly HashSet<string> CarefulTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".pfx", ".p12", ".jks", ".keystore", ".ppk", ".mdb", ".accdb", ".bak", ".sql", ".exe", ".dll", ".apk", ".zip", ".7z", ".rar",
    };

    /// <summary>Why a file should not go into git without a thought, or null. Such files start without a tick.</summary>
    public static string? WhyCareful(string folder, FileChange f)
    {
        if (f.Kind == "Deleted") return null;
        if (f.Kind == "Conflict") return "Not solved yet";
        if (f.Path.EndsWith('/')) return "Another project";
        var name = Path.GetFileName(f.Path);
        if (name.Equals(".env", StringComparison.OrdinalIgnoreCase) || (name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) && !name.Contains("example", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("sample", StringComparison.OrdinalIgnoreCase))) return "May hold passwords";
        if (name.StartsWith("id_rsa", StringComparison.OrdinalIgnoreCase) || name.StartsWith("id_ed25519", StringComparison.OrdinalIgnoreCase)) return "May be a key";
        // A changed file of this type is already in the history, so only new ones are worth a question.
        if (f.Kind == "New" && CarefulTypes.Contains(Path.GetExtension(name))) return "Key, data or program";
        try { if (new FileInfo(Path.Combine(folder, f.Path)) is { Exists: true, Length: > 50L * 1024 * 1024 } big) return "Big: " + Format.Bytes(big.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    /// <summary>Commits exactly these files as they are on the disk now; whatever else was staged stays staged.</summary>
    public static async Task<ActionResult> CommitAsync(string folder, IReadOnlyList<FileChange> files, string message, CancellationToken ct)
    {
        if (files.Count == 0) return new(false, "Tick at least one file.");
        if (string.IsNullOrWhiteSpace(message)) return new(false, "Write what you changed.");
        var head = await Git.RunAsync(folder, Long, ct, "symbolic-ref", "-q", "HEAD").ConfigureAwait(false);
        if (!head.Ok) return new(false, "The project is not on a branch, so a commit could get lost. Switch to a branch first.");

        // Names go through standard input: there may be too many for a command line. ":(literal)" keeps * and [ ] as plain letters.
        var names = files.SelectMany(f => f.OldPath == null ? new[] { f.Path } : new[] { f.OldPath, f.Path }).Distinct().ToList();
        // "add" is needed for new files only; a name that is gone from both the disk and the index would stop it.
        var fresh = files.Where(f => f.Kind == "New").Select(f => f.Path).ToList();
        static string List(IEnumerable<string> paths) => string.Concat(paths.Select(p => ":(literal)" + p + "\0"));
        if (fresh.Count > 0)
        {
            var add = await Git.RunAsync(folder, Long, List(fresh), false, ct, "add", "--pathspec-from-file=-", "--pathspec-file-nul").ConfigureAwait(false);
            if (!add.Ok) return new(false, Words(add));
        }
        var commit = await Git.RunAsync(folder, Long, List(names), false, ct, "commit", "--only", "--quiet", "-m", message.Replace("\r\n", "\n").Trim(),
            "--pathspec-from-file=-", "--pathspec-file-nul").ConfigureAwait(false);
        return commit.Ok ? new(true, files.Count == 1 ? "1 file committed." : $"{files.Count} files committed.") : new(false, Words(commit));
    }

    /// <summary>The commits a push would send, newest first.</summary>
    public static async Task<IReadOnlyList<CommitInfo>> ToPushAsync(string folder, CancellationToken ct) =>
        (await ProjectReader.HistoryAsync(folder, 0, 200, ct).ConfigureAwait(false)).Where(c => !c.Pushed).ToList();

    /// <summary>Pushes the current branch to its own place on GitHub, and nothing else.</summary>
    public static async Task<ActionResult> PushAsync(string folder, CancellationToken ct)
    {
        var head = await Git.RunAsync(folder, Long, ct, "symbolic-ref", "-q", "--short", "HEAD").ConfigureAwait(false);
        if (!head.Ok) return new(false, "The project is not on a branch. Switch to a branch first.");
        var branch = head.Out.Trim();
        var remote = await ProjectReader.RemoteAsync(folder, ct).ConfigureAwait(false);
        if (remote == null) return new(false, "This project has no GitHub address yet.");
        var up = await Git.RunAsync(folder, Long, ct, "config", "--get", $"branch.{branch}.merge").ConfigureAwait(false);
        var target = up.Ok && up.Out.Trim().StartsWith("refs/heads/", StringComparison.Ordinal) ? up.Out.Trim() : "refs/heads/" + branch;
        var args = new List<string> { "push", "--porcelain", "--no-force" };
        if (!up.Ok) args.Add("--set-upstream");
        args.AddRange(new[] { remote, $"refs/heads/{branch}:{target}" });
        var push = await Git.RunAsync(folder, Long, null, true, ct, args.ToArray()).ConfigureAwait(false);
        if (push.Ok) return new(true, "Pushed to GitHub.");
        var words = Words(push);
        return new(false, words.Contains("fetch first", StringComparison.OrdinalIgnoreCase) || words.Contains("non-fast-forward", StringComparison.OrdinalIgnoreCase)
            ? "GitHub has newer commits, so nothing was pushed. Pull them first, then push again.\n\n" + words : words);
    }

    private static string Words(GitOutput o)
    {
        // git's "hint:" lines speak about commands to type
        var text = string.Join('\n', (Git.HideLogin(o.Out) + "\n" + o.Error).Split('\n').Select(l => l.TrimEnd()).Where(l => !l.StartsWith("hint:", StringComparison.Ordinal) && l != "Done")).Trim();
        return text.Length > 0 ? text : string.Create(CultureInfo.InvariantCulture, $"Git stopped (code {o.Code}).");
    }
}
