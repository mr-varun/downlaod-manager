using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vdm.Core.Projects;

namespace Vdm.App;

/// <summary>Runs the checks of the Projects page. One runs at a time, and goes on when another page is opened.</summary>
internal sealed class ProjectService
{
    private ProjectList? _list;
    private CancellationTokenSource? _run;

    public ProjectList List => _list ??= new ProjectList(Path.Combine(WindowsIntegration.DataDir, "projects.json"));
    public bool Busy => _run != null;
    /// <summary>What is going on now, or how the last run ended.</summary>
    public string Message { get; private set; } = "";
    public DateTime? RefreshedAt { get; private set; }
    /// <summary>How far the running check is, 0 to 1.</summary>
    public double Progress { get; private set; }

    /// <summary>One project was read again. Comes on any thread.</summary>
    public event Action<Project>? ProjectRead;
    /// <summary>A run started or ended, or its message changed. Comes on any thread.</summary>
    public event Action? Changed;

    public Task RefreshAsync() => RunAsync(async ct => { await ReadAllAsync(ct).ConfigureAwait(false); return ""; });

    /// <summary>Looks for new and removed projects, then reads them all.</summary>
    public Task ScanAsync() => RunAsync(async ct =>
    {
        var scan = await Task.Run(() => ProjectScanner.Scan(List.Roots, ct, root => Say($"Looking for projects in {root}…")), ct).ConfigureAwait(false);
        var (added, removed) = List.Apply(scan);
        await ReadAllAsync(ct).ConfigureAwait(false);
        var words = new List<string>();
        if (added.Count > 0) words.Add($"{added.Count} new: {Names(added)}.");
        if (removed.Count > 0) words.Add($"{removed.Count} no longer there, taken off the list: {Names(removed)}.");
        if (words.Count == 0) words.Add("No new or removed projects.");
        var missing = List.Roots.Where(r => scan.Unreadable.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0) words.Add($"{string.Join(", ", missing)} could not be read, so its projects were left as they are.");
        return string.Join(" ", words);
    });

    /// <summary>Reads one project again after a commit or push, and keeps the words about it on the page.</summary>
    public async Task AfterActionAsync(Project p, string words, bool online)
    {
        try { await Task.Run(() => List.RefreshOneAsync(p, online, CancellationToken.None)); }
        catch (Exception e) { WindowsIntegration.Log(e, "Projects"); }
        if (_run == null && words.Length > 0) Message = words;
        ProjectRead?.Invoke(p);
        Changed?.Invoke();
    }

    private async Task ReadAllAsync(CancellationToken ct)
    {
        Say("Checking with GitHub…");
        int done = 0, all = Math.Max(1, List.Projects.Count(p => !p.Hidden) * 2); // each one twice: this PC, then GitHub
        await List.RefreshAsync(online: true, p =>
        {
            Progress = Math.Min(1, Interlocked.Increment(ref done) / (double)all);
            ProjectRead?.Invoke(p);
        }, ct).ConfigureAwait(false);
        RefreshedAt = DateTime.Now;
    }

    private static string Names(IReadOnlyList<Project> p) => string.Join(", ", p.Take(5).Select(x => x.Name)) + (p.Count > 5 ? $" and {p.Count - 5} more" : "");

    private void Say(string text) { Message = text; Changed?.Invoke(); }

    private async Task RunAsync(Func<CancellationToken, Task<string>> work)
    {
        if (_run != null) return;
        var run = _run = new CancellationTokenSource();
        string end = "";
        Progress = 0;
        try { end = await Task.Run(() => work(run.Token)); }
        catch (OperationCanceledException) { end = "Stopped."; }
        catch (Exception e)
        {
            WindowsIntegration.Log(e, "Projects");
            end = "The check stopped: " + e.Message;
        }
        finally
        {
            _run = null;
            run.Dispose();
            Say(end);
        }
    }

    public void Stop() { try { _run?.Cancel(); } catch (ObjectDisposedException) { } }
}
