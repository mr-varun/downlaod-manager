using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Vdm.Core.Projects;

public sealed record GitOutput(int Code, string Out, string Error)
{
    public bool Ok => Code == 0;
}

/// <summary>
/// Runs git for the Projects page. Reading never changes a project ("fetch" only writes what GitHub has into the
/// hidden .git folder); commit and push are in <see cref="ProjectActions"/> and run only when the user presses them.
/// </summary>
public static class Git
{
    /// <summary>The git program; tests and other PCs can point it elsewhere.</summary>
    public static string Program { get; set; } = "git";

    public static Task<GitOutput> RunAsync(string folder, TimeSpan timeout, CancellationToken ct, params string[] args) =>
        RunAsync(folder, timeout, null, false, ct, args);

    /// <param name="input">Text for git's standard input.</param>
    /// <param name="maySignIn">The user is there: git may open its sign-in window.</param>
    public static async Task<GitOutput> RunAsync(string folder, TimeSpan timeout, string? input, bool maySignIn, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo(Program)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        // Never start another program that a project's own settings name, and never clean up in the background.
        foreach (var a in new[] { "-c", "core.fsmonitor=false", "-c", "gc.auto=0", "-c", "maintenance.auto=false", "-c", "core.quotepath=false", "-c", "color.ui=false" })
            psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";    // looking at a project must not write its index
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";   // a missing sign-in is reported, not asked for
        if (!maySignIn) psi.Environment["GCM_INTERACTIVE"] = "never";
        psi.Environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";
        psi.Environment["GIT_PAGER"] = "";
        psi.Environment["LC_ALL"] = "C.UTF-8";
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE" }) psi.Environment.Remove(name);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        using var p = new Process { StartInfo = psi };
        p.Start();
        var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try { if (input != null) await p.StandardInput.WriteAsync(input).ConfigureAwait(false); p.StandardInput.Close(); }
        catch (IOException) { /* git ended before it read everything; its exit code says why */ }
        try
        {
            await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            ct.ThrowIfCancellationRequested();
            return new GitOutput(-1, "", "timed out");
        }
        return new GitOutput(p.ExitCode, await output.ConfigureAwait(false), HideLogin(await error.ConfigureAwait(false)));
    }

    /// <summary>Takes a user name or token out of web addresses: it must never be shown or saved.</summary>
    public static string HideLogin(string text) => Regex.Replace(text, @"(?<=://)[^/\s@]+@", "");

    /// <summary>The web page of a remote (https://host/owner/name), or null for a folder or an unknown form.</summary>
    public static string? WebAddress(string remote)
    {
        remote = remote.Trim();
        var m = Regex.Match(remote, @"^(?:ssh://)?git@(?<host>[\w.-]+)(?::\d+)?[:/](?<path>[^\s?#]+)$");
        if (!m.Success) m = Regex.Match(remote, @"^https?://(?:[^/\s@]+@)?(?<host>[\w.-]+(?::\d+)?)/(?<path>[^\s?#]+)$");
        if (!m.Success) return null;
        var path = m.Groups["path"].Value.TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        return $"https://{m.Groups["host"].Value}/{path}";
    }
}
