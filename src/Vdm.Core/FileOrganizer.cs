using System.Text.Json;

namespace Vdm.Core;

/// <summary>One file the organiser will move (or moved): from the folder into its category sub-folder.</summary>
public sealed class OrganizeMove
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Category { get; set; } = "";
}

/// <summary>What "Organise" would do in a folder, before anything is moved.</summary>
public sealed class OrganizePlan
{
    public string Folder { get; init; } = "";
    public List<OrganizeMove> Moves { get; } = new();
    /// <summary>Files left alone on purpose, with the reason (unfinished downloads, shortcuts...).</summary>
    public List<(string File, string Reason)> Skipped { get; } = new();

    public IEnumerable<(string Category, int Count, long Bytes)> Summary() =>
        Moves.GroupBy(m => m.Category)
             .Select(g => (g.Key, g.Count(), g.Sum(m => SafeLength(m.From))))
             .OrderByDescending(x => x.Item2);

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; } catch (Exception) { return 0; }
    }
}

public sealed class OrganizeResult
{
    public List<OrganizeMove> Moved { get; } = new();
    public List<(string File, string Reason)> Failed { get; } = new();
}

/// <summary>
/// Sorts the files directly inside a folder into category sub-folders (Video, Documents, Compressed...).
/// Never overwrites: a name that's taken gets " (1)". Sub-folders, hidden and system files, and
/// unfinished downloads are left alone. The last run is written to an undo file so it can be put back.
/// </summary>
public static class FileOrganizer
{
    // Downloads still being written by VDM or a browser, and things that only make sense where they are.
    private static readonly HashSet<string> LeaveAlone = new(StringComparer.OrdinalIgnoreCase)
    {
        ".vdmpart", ".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp", ".temp",
        ".!ut", ".!qb", ".lnk", ".url", ".ini", ".sys", ".dll",
    };

    public static OrganizePlan Plan(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The folder doesn't exist: " + folder);
        var plan = new OrganizePlan { Folder = folder };
        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            FileAttributes attr;
            try { attr = File.GetAttributes(file); }
            catch (Exception) { continue; }
            if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            var name = Path.GetFileName(file);
            var ext = Path.GetExtension(name);
            if (LeaveAlone.Contains(ext))
            {
                plan.Skipped.Add((name, ext is ".lnk" or ".url" ? "shortcut" : ext is ".ini" or ".sys" or ".dll" ? "system file" : "unfinished download"));
                continue;
            }
            var category = Categories.For(name);
            plan.Moves.Add(new OrganizeMove { From = file, To = Path.Combine(folder, category, name), Category = category });
        }
        return plan;
    }

    /// <summary>Moves the planned files and saves what it did to <paramref name="undoPath"/>.</summary>
    public static OrganizeResult Apply(OrganizePlan plan, string undoPath)
    {
        var result = new OrganizeResult();
        var created = new List<string>();
        try
        {
            foreach (var move in plan.Moves)
            {
                var name = Path.GetFileName(move.From);
                try
                {
                    if (!File.Exists(move.From)) { result.Failed.Add((name, "no longer there")); continue; }
                    var dir = Path.GetDirectoryName(move.To)!;
                    if (!Directory.Exists(dir)) { Directory.CreateDirectory(dir); created.Add(dir); }
                    var dest = FileNameHelper.UniquePath(dir, name);
                    File.Move(move.From, dest, overwrite: false);
                    result.Moved.Add(new OrganizeMove { From = move.From, To = dest, Category = move.Category });
                }
                catch (IOException ex) { result.Failed.Add((name, ex.HResult == unchecked((int)0x80070020) ? "in use by another program" : ex.Message)); }
                catch (UnauthorizedAccessException) { result.Failed.Add((name, "no permission")); }
            }
        }
        finally
        {
            if (result.Moved.Count > 0)
            {
                var log = new UndoLog { Folder = plan.Folder, At = DateTime.Now, Moves = result.Moved, CreatedFolders = created };
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(undoPath))!);
                AtomicFile.WriteAllText(undoPath, JsonSerializer.Serialize(log));
            }
        }
        return result;
    }

    /// <summary>Folder and time of the last organise that can still be undone, or null.</summary>
    public static (string Folder, DateTime At)? LastRun(string undoPath)
    {
        var log = ReadLog(undoPath);
        return log == null ? null : (log.Folder, log.At);
    }

    /// <summary>Moves the files of the last organise back. A file is skipped if it was moved or its old name is taken.</summary>
    public static OrganizeResult Undo(string undoPath)
    {
        var result = new OrganizeResult();
        var log = ReadLog(undoPath) ?? throw new InvalidOperationException("There is nothing to undo.");
        foreach (var move in Enumerable.Reverse(log.Moves))
        {
            var name = Path.GetFileName(move.To);
            try
            {
                if (!File.Exists(move.To)) { result.Failed.Add((name, "no longer in " + move.Category)); continue; }
                if (File.Exists(move.From)) { result.Failed.Add((name, "a file with its old name is back in the folder")); continue; }
                File.Move(move.To, move.From, overwrite: false);
                result.Moved.Add(new OrganizeMove { From = move.To, To = move.From, Category = move.Category });
            }
            catch (IOException ex) { result.Failed.Add((name, ex.Message)); }
            catch (UnauthorizedAccessException) { result.Failed.Add((name, "no permission")); }
        }
        foreach (var dir in log.CreatedFolders)
        {
            try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (result.Failed.Count == 0) File.Delete(undoPath);
        else
        {
            // Keep what couldn't be put back, so a second undo can try again.
            var left = log.Moves.Where(m => File.Exists(m.To)).ToList();
            AtomicFile.WriteAllText(undoPath, JsonSerializer.Serialize(new UndoLog { Folder = log.Folder, At = log.At, Moves = left, CreatedFolders = log.CreatedFolders }));
        }
        return result;
    }

    private static UndoLog? ReadLog(string undoPath)
    {
        try
        {
            if (!File.Exists(undoPath)) return null;
            var log = JsonSerializer.Deserialize<UndoLog>(File.ReadAllText(undoPath));
            return log is { Moves.Count: > 0 } ? log : null;
        }
        catch (Exception) { return null; }
    }

    private sealed class UndoLog
    {
        public string Folder { get; set; } = "";
        public DateTime At { get; set; }
        public List<OrganizeMove> Moves { get; set; } = new();
        public List<string> CreatedFolders { get; set; } = new();
    }
}
