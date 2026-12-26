using System.Diagnostics;
using Vdm.Core.Projects;

namespace Vdm.Core.Tests;

/// <summary>The Projects page, on real git projects in a temporary folder.</summary>
public abstract class ProjectTestBase : IDisposable
{
    protected readonly string _root = Path.Combine(Path.GetTempPath(), "vdm-projects-" + Guid.NewGuid().ToString("N"));
    protected readonly CancellationToken _ct = CancellationToken.None;

    protected ProjectTestBase() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    protected static string Run(string folder, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "core.hooksPath=none", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false" }) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, string.Join(' ', args) + ": " + error.Result);
        return text.Trim();
    }

    protected string Make(string name, bool commit = true)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        Run(dir, "init", "-q", "-b", "main");
        if (commit) Commit(dir, "first.txt", "First");
        return dir;
    }

    protected static void Commit(string dir, string file, string message)
    {
        File.WriteAllText(Path.Combine(dir, file), message);
        Run(dir, "add", "-A");
        Run(dir, "commit", "-q", "-m", message);
    }

    /// <summary>A project whose "GitHub" is a bare repository in the same temporary folder.</summary>
    protected (string Dir, string Online) MakePushed(string name)
    {
        var dir = Make(name);
        var online = Path.Combine(_root, name + "-online.git");
        Run(_root, "init", "-q", "--bare", "-b", "main", online);
        Run(dir, "remote", "add", "origin", online);
        Run(dir, "push", "-q", "-u", "origin", "main");
        return (dir, online);
    }

    protected static string Texts(ProjectState s) => string.Join(" | ", s.Notes.Select(n => n.Text));
}

public sealed class ProjectActionTests : ProjectTestBase
{
    // The user name for commits made by Saathi itself comes from the project's settings.
    private static void Sign(string dir)
    {
        Run(dir, "config", "user.name", "Test");
        Run(dir, "config", "user.email", "test@example.invalid");
        Run(dir, "config", "commit.gpgsign", "false");
        Run(dir, "config", "core.autocrlf", "false");
        Run(dir, "config", "core.hooksPath", ".git/hooks");
    }

    [Fact]
    public async Task CommitTakesOnlyTheTickedFilesAlsoWhenOthersWereStaged()
    {
        var (dir, _) = MakePushed("a");
        Sign(dir);
        Commit(dir, "old name.txt", "A longer text so that git sees the rename");
        Commit(dir, "gone.txt", "Gone");
        Run(dir, "mv", "old name.txt", "ನವ name.txt");
        File.Delete(Path.Combine(dir, "gone.txt"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "sub", "new.txt"), "new");
        File.WriteAllText(Path.Combine(dir, "later.txt"), "not yet");
        Run(dir, "add", "later.txt");
        var files = await ProjectReader.ChangedFilesAsync(dir, _ct);
        Assert.Equal(4, files.Count);

        var r = await ProjectActions.CommitAsync(dir, files.Where(f => f.Path != "later.txt").ToList(), "Say \"hi\"\n\n- second line", _ct);
        Assert.True(r.Ok, r.Text);
        Assert.Equal(new[] { new FileChange("New", "later.txt") }, await ProjectReader.ChangedFilesAsync(dir, _ct));
        Assert.Equal("Say \"hi\"\n\n- second line", Run(dir, "log", "-1", "--format=%B").Replace("\r", ""));
        Assert.Equal(4, (await ProjectReader.CommitFilesAsync(dir, Run(dir, "rev-parse", "HEAD"), _ct)).Count); // a rename is a deleted and a new file
    }

    [Fact]
    public async Task AFailedCheckStopsTheCommitAndItsWordsAreShown()
    {
        var (dir, _) = MakePushed("a");
        Sign(dir);
        File.WriteAllText(Path.Combine(dir, ".git", "hooks", "pre-commit"), "#!/bin/sh\necho 'secret found in x.txt'\nexit 1\n");
        File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
        var r = await ProjectActions.CommitAsync(dir, await ProjectReader.ChangedFilesAsync(dir, _ct), "Try", _ct);
        Assert.False(r.Ok);
        Assert.Contains("secret found in x.txt", r.Text);
        Assert.Equal("First", (await ProjectReader.ReadAsync(dir, null, _ct)).LastSubject);
    }

    [Fact]
    public async Task PushSendsTheCommitsAndSetsUpANewBranch()
    {
        var (dir, online) = MakePushed("a");
        Commit(dir, "second.txt", "Second");
        Assert.Equal(new[] { "Second" }, (await ProjectActions.ToPushAsync(dir, _ct)).Select(c => c.Subject));
        var r = await ProjectActions.PushAsync(dir, _ct);
        Assert.True(r.Ok, r.Text);
        Assert.Equal("Second", Run(online, "log", "-1", "--format=%s", "main"));

        Run(dir, "checkout", "-q", "-b", "idea");
        Commit(dir, "idea.txt", "Idea");
        Assert.True((await ProjectActions.PushAsync(dir, _ct)).Ok);
        Assert.Equal("Idea", Run(online, "log", "-1", "--format=%s", "idea"));
        Assert.Equal("Clean, pushed", Texts(await ProjectReader.CheckOnlineAsync(dir, null, _ct)));
    }

    [Fact]
    public async Task PushNeverOverwritesNewerWorkOnGitHub()
    {
        var (dir, online) = MakePushed("a");
        var other = Path.Combine(_root, "other-pc");
        Run(_root, "clone", "-q", online, other);
        Commit(other, "theirs.txt", "Theirs");
        Run(other, "push", "-q");
        Commit(dir, "mine.txt", "Mine");
        Run(dir, "config", "push.default", "matching");
        var r = await ProjectActions.PushAsync(dir, _ct);
        Assert.False(r.Ok);
        Assert.StartsWith("GitHub has newer commits", r.Text);
        Assert.Equal("Theirs", Run(online, "log", "-1", "--format=%s", "main"));
    }

    [Theory]
    [InlineData(".env", true)]
    [InlineData("app/.env.local", true)]
    [InlineData("app/.env.example", false)]
    [InlineData("keys/release.JKS", true)]
    [InlineData("data/bank.mdb", true)]
    [InlineData("tools/inner/", true)]
    [InlineData("src/Program.cs", false)]
    public void FilesThatMayHoldSecretsOrDataAreNamed(string path, bool careful) => Assert.Equal(careful, ProjectActions.WhyCareful(_root, new FileChange("New", path)) != null);
}

public sealed class ProjectTests : ProjectTestBase
{
    [Fact]
    public async Task PushedProjectIsClean()
    {
        var (dir, _) = MakePushed("a");
        var s = await ProjectReader.CheckOnlineAsync(dir, null, _ct);
        Assert.Equal("Clean, pushed", Texts(s));
        Assert.Equal(("main", "First", OnlineState.Found, false), (s.Branch, s.LastSubject, s.Online, s.NeedsWork));
        Assert.NotNull(s.OnlineCheckedAt);
        Assert.NotNull(s.LastDate);
    }

    [Fact]
    public async Task ChangedAndUnpushedAreBothShown()
    {
        var (dir, _) = MakePushed("a");
        Commit(dir, "second.txt", "Second");
        File.WriteAllText(Path.Combine(dir, "first.txt"), "changed");
        File.WriteAllText(Path.Combine(dir, "new file ಕನ್ನಡ.txt"), "new");
        var s = await ProjectReader.CheckOnlineAsync(dir, null, _ct);
        Assert.Equal("2 files not committed | 1 commit not pushed", Texts(s));
        Assert.Equal(ProjectNeed.NotCommitted, s.Need);
        Assert.True(s.NeedsWork);
        var files = await ProjectReader.ChangedFilesAsync(dir, _ct);
        Assert.Equal(new[] { new FileChange("Changed", "first.txt"), new FileChange("New", "new file ಕನ್ನಡ.txt") }, files);
    }

    [Fact]
    public async Task AnotherBranchThatWasNeverPushedIsNamedButIsNoWorkToDo()
    {
        var (dir, _) = MakePushed("a");
        Run(dir, "checkout", "-q", "-b", "idea");
        Commit(dir, "idea.txt", "Idea");
        Run(dir, "checkout", "-q", "main");
        var s = await ProjectReader.CheckOnlineAsync(dir, null, _ct);
        Assert.Equal("Clean, pushed | 1 commit only here, in branch idea", Texts(s));
        Assert.Equal((ProjectNeed.Clean, false), (s.Need, s.NeedsWork));
    }

    [Fact]
    public async Task RenamedDeletedAndStashedWorkIsCounted()
    {
        var (dir, _) = MakePushed("a");
        Commit(dir, "old name.txt", "A longer text so that git sees the rename");
        Commit(dir, "gone.txt", "Gone");
        File.WriteAllText(Path.Combine(dir, "first.txt"), "put aside");
        Run(dir, "stash", "-q");
        Run(dir, "mv", "old name.txt", "new name.txt");
        File.Delete(Path.Combine(dir, "gone.txt"));
        var s = await ProjectReader.ReadAsync(dir, null, _ct);
        Assert.Equal((2, 1), (s.Changed, s.Stashed));
        var files = await ProjectReader.ChangedFilesAsync(dir, _ct);
        Assert.Equal(new[] { new FileChange("Deleted", "gone.txt"), new FileChange("Renamed", "new name.txt") { OldPath = "old name.txt" } }, files.OrderBy(f => f.Path));
    }

    [Fact]
    public async Task CommitsThatOnlyGitHubHasAreShown()
    {
        var (dir, online) = MakePushed("a");
        var other = Path.Combine(_root, "other-pc");
        Run(_root, "clone", "-q", online, other);
        Commit(other, "from-other.txt", "From the other PC");
        Run(other, "push", "-q");
        Assert.Equal(0, (await ProjectReader.ReadAsync(dir, null, _ct)).Behind);
        var s = await ProjectReader.CheckOnlineAsync(dir, null, _ct);
        Assert.Equal("GitHub has 1 newer commit", Texts(s));
        Assert.False(File.Exists(Path.Combine(dir, "from-other.txt")));
    }

    [Fact]
    public async Task MissingOnlineCopyIsNeverCalledPushed()
    {
        var alone = await ProjectReader.CheckOnlineAsync(Make("alone"), null, _ct);
        Assert.Equal("No GitHub copy", Texts(alone));

        var (dir, online) = MakePushed("a");
        var before = await ProjectReader.CheckOnlineAsync(dir, null, _ct);
        Directory.Move(online, online + "-deleted");
        var after = await ProjectReader.CheckOnlineAsync(dir, before, _ct);
        Assert.Equal("Not found on GitHub", Texts(after));
        Assert.True(after.NeedsWork);
        // A look without the internet must not forget it.
        Assert.Equal("Not found on GitHub", Texts(await ProjectReader.ReadAsync(dir, after, _ct)));
    }

    [Fact]
    public async Task WithoutInternetTheLastAnswerStays()
    {
        var dir = Make("a");
        Run(dir, "remote", "add", "origin", "http://127.0.0.1:1/owner/a.git");
        var never = await ProjectReader.CheckOnlineAsync(dir, null, _ct);
        Assert.Equal("1 commit not pushed | GitHub not checked", Texts(never));
        never.Online = OnlineState.NotFound;
        var again = await ProjectReader.CheckOnlineAsync(dir, never, _ct);
        Assert.Equal("Not found on GitHub | GitHub not checked", Texts(again));
    }

    [Fact]
    public async Task EmptyAndBrokenProjectsSaySo()
    {
        var s = await ProjectReader.CheckOnlineAsync(Make("empty", commit: false), null, _ct);
        Assert.Contains("No commits yet", Texts(s));
        Assert.Empty(await ProjectReader.HistoryAsync(Path.Combine(_root, "empty"), 0, 10, _ct));
        Assert.Equal("The folder is not there", Texts(await ProjectReader.ReadAsync(Path.Combine(_root, "none"), null, _ct)));
    }

    [Fact]
    public async Task HistoryShowsWhatIsPushedAndTheFilesOfACommit()
    {
        var (dir, _) = MakePushed("a");
        Commit(dir, "second.txt", "Second: with \"quotes\"");
        var h = await ProjectReader.HistoryAsync(dir, 0, 10, _ct);
        Assert.Equal(new[] { ("Second: with \"quotes\"", false), ("First", true) }, h.Select(c => (c.Subject, c.Pushed)));
        Assert.Equal("First", Assert.Single(await ProjectReader.HistoryAsync(dir, 1, 10, _ct)).Subject);
        Assert.Equal(new[] { new FileChange("New", "second.txt") }, await ProjectReader.CommitFilesAsync(dir, h[0].Hash, _ct));
        Assert.Equal(new[] { new FileChange("New", "first.txt") }, await ProjectReader.CommitFilesAsync(dir, h[1].Hash, _ct));
        await Assert.ThrowsAsync<ArgumentException>(() => ProjectReader.CommitFilesAsync(dir, "--output=x", _ct));
    }

    [Fact]
    public async Task LookingWritesNothingInTheProject()
    {
        var (dir, _) = MakePushed("a");
        File.SetLastWriteTimeUtc(Path.Combine(dir, "first.txt"), DateTime.UtcNow.AddHours(-3)); // a plain "git status" would now rewrite the index
        string Snapshot() => string.Join('\n', Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order().Select(f => $"{f} {new FileInfo(f).Length} {File.GetLastWriteTimeUtc(f).Ticks}"));
        var before = Snapshot();
        await ProjectReader.CheckOnlineAsync(dir, null, _ct);
        await ProjectReader.ChangedFilesAsync(dir, _ct);
        await ProjectReader.HistoryAsync(dir, 0, 10, _ct);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void ScanFindsProjectsInsideProjectsAndSkipsToolFolders()
    {
        var a = Make("a");
        var inner = Make(Path.Combine("a", "tools", "inner"));
        Make(Path.Combine("a", "node_modules", "lib"));
        Directory.CreateDirectory(Path.Combine(_root, "plain"));
        Directory.CreateDirectory(Path.Combine(_root, "broken", ".git"));
        var scan = ProjectScanner.Scan(new[] { _root, Path.Combine(_root, "no-such-drive") }, _ct);
        Assert.Equal(new[] { a, inner }, scan.Found.Order());
        Assert.Equal(new[] { Path.Combine(_root, "no-such-drive") }, scan.Unreadable);
    }

    [Fact]
    public void ListAddsNewDropsGoneAndKeepsWhatCouldNotBeRead()
    {
        var file = Path.Combine(_root, "projects.json");
        var list = new ProjectList(file);
        list.SetRoots(new[] { @"Q:\", @"R:\" });
        list.Apply(new ScanResult(new[] { @"Q:\one", @"Q:\two", @"R:\three", @"Q:\Rest\four" }, Array.Empty<string>()));
        list.SetHidden(list.Projects.First(p => p.Name == "one"), true);

        var (added, removed) = list.Apply(new ScanResult(new[] { @"q:\ONE", @"Q:\five" }, new[] { @"R:\" }));
        Assert.Equal(new[] { "five" }, added.Select(p => p.Name));
        Assert.Equal(new[] { "four", "two" }, removed.Select(p => p.Name).Order());

        var again = new ProjectList(file);
        Assert.Equal(new[] { "five", "one", "three" }, again.Projects.Select(p => p.Name).Order());
        Assert.True(again.Projects.Single(p => p.Name == "one").Hidden);
        Assert.Equal(new[] { @"Q:\", @"R:\" }, again.Roots);
    }

    [Fact]
    public async Task RefreshReadsAllButHiddenOnesAndSaves()
    {
        var (dir, _) = MakePushed("a");
        var hidden = Make("hidden");
        var file = Path.Combine(_root, "list", "projects.json");
        var list = new ProjectList(file);
        list.Apply(new ScanResult(new[] { dir, hidden }, Array.Empty<string>()));
        list.SetHidden(list.Projects[1], true);
        int calls = 0;
        await list.RefreshAsync(online: true, _ => Interlocked.Increment(ref calls), _ct);
        Assert.Equal(2, calls);
        var again = new ProjectList(file).Projects;
        Assert.Equal("Clean, pushed", Texts(again[0].State!));
        Assert.Null(again[1].State);
    }

    [Fact]
    public async Task LanguageIgnoresLibrariesAndAnOwnNameStays()
    {
        var dir = Make("a");
        Directory.CreateDirectory(Path.Combine(dir, "assets"));
        foreach (var f in new[] { "one.php", "two.php", "tool.py", "assets/x.js", "assets/y.js", "assets/z.js" }) File.WriteAllText(Path.Combine(dir, f), "x");
        Run(dir, "add", "-A");
        Assert.Equal("PHP", (await ProjectReader.ReadAsync(dir, null, _ct)).Language);

        var file = Path.Combine(_root, "projects.json");
        var list = new ProjectList(file);
        list.Apply(new ScanResult(new[] { dir }, Array.Empty<string>()));
        list.SetLabel(list.Projects[0], " My shop ");
        Assert.Equal("My shop", new ProjectList(file).Projects[0].Name);
        list.SetLabel(list.Projects[0], " ");
        Assert.Equal("a", new ProjectList(file).Projects[0].Name);
    }

    [Theory]
    [InlineData("https://github.com/owner/name.git\n", "https://github.com/owner/name")]
    [InlineData("https://user:ghp_secret@github.com/owner/name", "https://github.com/owner/name")]
    [InlineData("git@github.com:owner/name.git", "https://github.com/owner/name")]
    [InlineData("ssh://git@github.com:22/owner/name.git", "https://github.com/owner/name")]
    [InlineData(@"D:\copies\name.git", null)]
    [InlineData("file:///C:/Windows/System32/calc.exe", null)]
    public void WebAddressHasNoLoginAndIsAlwaysAWebPage(string remote, string? web) => Assert.Equal(web, Git.WebAddress(remote));

    [Fact]
    public void LoginsAreTakenOutOfErrors() =>
        Assert.Equal("fatal: unable to access 'https://github.com/o/n.git/'", Git.HideLogin("fatal: unable to access 'https://user:ghp_secret@github.com/o/n.git/'"));
}
