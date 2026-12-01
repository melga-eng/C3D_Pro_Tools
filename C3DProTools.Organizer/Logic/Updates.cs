using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace C3DProTools.Organizer;

/// <summary>A newer copy of a model in the clash folder.</summary>
public sealed class UpdateItem
{
    public ModelEntry Model { get; set; } = new();
    public FoundFile Current { get; set; } = new();
    public FoundFile Newer { get; set; } = new();
    public bool Use { get; set; } = true;
}

/// <summary>A downloaded model that is neither in the clash folder nor left out.</summary>
public sealed class NewItem
{
    public FoundFile File { get; set; } = new();
    public string Key { get; set; } = "";
    /// <summary>Network or partner name from the clash matrix, "" when no search set matches.</summary>
    public string Network { get; set; } = "";
    public List<string> Areas { get; set; } = new();
    /// <summary>Folder in the clash folder it would go into (relative).</summary>
    public string Folder { get; set; } = "";
    /// <summary>"Replaces the IFC model JCB … in Central", when a shop drawing arrives for an IFC model.</summary>
    public string Note { get; set; } = "";
}

public sealed class UpdateScan
{
    public List<UpdateItem> Updates { get; } = new();
    public List<NewItem> New { get; } = new();
    /// <summary>Newer-dated copies whose content is the same as the clash folder's (skipped).</summary>
    public int SameContent { get; set; }
    /// <summary>Models in the register whose file is gone from the clash folder.</summary>
    public List<ModelEntry> Missing { get; } = new();
    public DateTime Utc { get; set; } = DateTime.UtcNow;
}

public static class Updates
{
    /// <summary>A copy counts as newer when it is dated more than a minute after the clash folder's copy.</summary>
    static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    /// <param name="managed">Model files in the clash folder (full paths).</param>
    /// <param name="sources">Model files in the download folders (full paths), the clash folder not included.</param>
    /// <param name="same">Whether two files have the same content.</param>
    /// <param name="networkOf">The clash matrix network or partner a file name belongs to ("" when none).</param>
    public static UpdateScan Find(string root, ProjectState state, IList<FoundFile> managed, IList<FoundFile> sources,
        Func<string, string, bool> same, Func<string, string> networkOf)
    {
        var scan = new UpdateScan();
        var onDisk = managed.ToDictionary(f => ProjectPaths.Relative(f.Path, root), StringComparer.OrdinalIgnoreCase);
        var mappedSources = new HashSet<string>(state.Models.Where(m => m.Source.Length > 0).Select(m => m.Source), StringComparer.OrdinalIgnoreCase);
        var open = sources.Where(s => !state.IsLeftOut(s.Path)).ToList();
        var byKey = open.ToLookup(s => Docs.Key(s.Path), StringComparer.OrdinalIgnoreCase);

        foreach (var model in state.Models)
        {
            if (!onDisk.TryGetValue(model.Path, out var current)) { scan.Missing.Add(model); continue; }
            string key = Docs.Key(model.Path);
            IEnumerable<FoundFile> candidates;
            if (model.Source.Length > 0)
            {
                // Its own download, or a renamed revision of it in the same download folder.
                string folder = Path.GetDirectoryName(model.Source) ?? "";
                candidates = byKey[key].Where(s => string.Equals(Path.GetDirectoryName(s.Path), folder, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                // No recorded download (review finding 2026-12-01): the same document, not taken by another model, from a
                // download folder of one of this model's areas. A folder naming no area is accepted only when this is the
                // one copy of that document in the clash folder (with copies per area, the area must be named).
                var areas = model.Areas;
                string suffix = Docs.Area(model.Path);
                bool perArea = state.Models.Count(m => Docs.Key(m.Path).Equals(key, StringComparison.OrdinalIgnoreCase)) > 1 || suffix.Length > 0;
                candidates = byKey[key].Where(s =>
                {
                    if (mappedSources.Contains(s.Path)) return false;
                    var named = Docs.AreasInPath(s.Path);
                    if (named.Count == 0) return !perArea;
                    return suffix.Length > 0 ? named.Contains(suffix) : named.Intersect(areas).Any();
                });
            }
            // Same file type only (2026-12-01: an .nwc of the same document was copied into the .nwd, which Navisworks
            // then could not open): an NWC and an NWD are different files, never an update of each other.
            string ext = Path.GetExtension(model.Path);
            candidates = candidates.Where(s => Path.GetExtension(s.Path).Equals(ext, StringComparison.OrdinalIgnoreCase));
            var newest = candidates.Where(s => s.ModifiedUtc > current.ModifiedUtc + Slack).OrderByDescending(s => s.ModifiedUtc).FirstOrDefault();
            if (newest == null) continue;
            if (!newest.OnlineOnly && same(newest.Path, current.Path)) { scan.SameContent++; continue; }
            // In the cloud only (Desktop Connector placeholder): ticked too; reading it on update downloads it (2026-12-01).
            scan.Updates.Add(new UpdateItem { Model = model, Current = current, Newer = newest, Use = true });
        }

        var managedKeys = new HashSet<string>(state.Models.Select(m => Docs.Key(m.Path)), StringComparer.OrdinalIgnoreCase);
        foreach (var group in byKey.Where(g => !managedKeys.Contains(g.Key)))
        {
            var file = group.Where(s => !mappedSources.Contains(s.Path)).OrderByDescending(s => s.ModifiedUtc).FirstOrDefault();
            if (file == null) continue;
            scan.New.Add(Describe(root, state, file, networkOf));
        }
        scan.New.Sort((a, b) => string.Compare(a.Network.Length == 0 ? "~" : a.Network, b.Network.Length == 0 ? "~" : b.Network, StringComparison.OrdinalIgnoreCase));
        return scan;
    }

    static NewItem Describe(string root, ProjectState state, FoundFile file, Func<string, string> networkOf)
    {
        var item = new NewItem { File = file, Key = Docs.Key(file.Path), Network = networkOf(file.Path) };
        var areas = Docs.AreasInPath(file.Path);
        item.Areas = areas.Count > 0 ? areas : new List<string>(Areas.All);
        // Beside the same deliverable from the other issuer, else beside a model of the same network in that area.
        string? component = state.Component(file.Path);
        var sameDeliverable = component == null ? null : state.Models.FirstOrDefault(m => state.Component(m.Path) == component);
        var sameNetwork = item.Network.Length == 0 ? null : state.Models
            .Where(m => networkOf(ProjectPaths.Full(m.Path, root)) == item.Network)
            .OrderByDescending(m => m.Areas.Intersect(item.Areas).Count()).FirstOrDefault();
        item.Folder = Path.GetDirectoryName((sameDeliverable ?? sameNetwork)?.Path ?? "") ?? "";
        if (Docs.Issuer(file.Path) == "FCC" && component != null)
        {
            var ifc = state.Models.Where(m => m.Use && Docs.Issuer(m.Path) == "JCB" && state.Component(m.Path) == component).ToList();
            var where = ifc.SelectMany(m => m.Areas).Intersect(item.Areas).ToList();
            if (ifc.Count > 0 && where.Count > 0)
                item.Note = "Added, it replaces the IFC model " + string.Join(", ", ifc.Select(m => Docs.Short(m.Path))) + " in " + string.Join(", ", Areas.All.Where(where.Contains)) + " (shop drawings over IFC).";
        }
        return item;
    }

    /// <summary>
    /// Replaces the clash folder's copy with the newer one. The old copy goes to _Archive\Organizer\&lt;time&gt;\&lt;same path&gt; first;
    /// the new one is copied beside it under a temporary name and only then moved into place, so a failed copy leaves the
    /// model as it was. Keeps the clash folder's file name.
    /// </summary>
    public static UpdateRecord Apply(string root, ProjectState state, UpdateItem item, DateTime now)
    {
        string target = ProjectPaths.Full(item.Model.Path, root);
        string archive = Path.Combine(root, "_Archive", "Organizer", now.ToString("yyyyMMdd-HHmmss"), item.Model.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        string temp = target + ".organizer-new";
        Writable(temp);
        File.Copy(item.Newer.Path, temp, true);
        Writable(temp);
        if (new FileInfo(temp).Length != new FileInfo(item.Newer.Path).Length) { File.Delete(temp); throw new IOException("The copy of " + item.Newer.Path + " is incomplete."); }
        File.Copy(target, archive, false);
        Writable(target);
        File.Move(temp, target, true);
        File.SetLastWriteTimeUtc(target, item.Newer.ModifiedUtc);
        item.Model.Source = item.Newer.Path;
        var record = new UpdateRecord { Utc = now.ToUniversalTime(), Model = item.Model.Path, Source = item.Newer.Path, Archive = ProjectPaths.Relative(archive, root) };
        state.History.Add(record);
        return record;
    }

    /// <summary>
    /// Downloads from Desktop Connector are read-only and a copy keeps that, so the next update or undo could not replace
    /// it ("Access denied", 2026-12-01). The clash folder's own copies are kept writable.
    /// </summary>
    static void Writable(string path)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.IsReadOnly) info.IsReadOnly = false;
    }

    /// <summary>What updating several models did.</summary>
    public sealed class Outcome { public int Updated, Same; public List<string> Failed { get; } = new(); }

    /// <summary>
    /// Updates the chosen models one by one. A copy only in the cloud (Desktop Connector placeholder) is downloaded by
    /// reading it, as opening it in Explorer does (2026-12-01): then, if its content is the same as yours, it is left. A
    /// model that cannot be read (Desktop Connector closed or signed out) is reported and the others go on.
    /// </summary>
    public static Outcome ApplyAll(string root, ProjectState state, IEnumerable<UpdateItem> items, DateTime now, Func<string, string, bool> same, Action<string>? say, Action? saved, System.Threading.CancellationToken cancel = default)
    {
        var o = new Outcome();
        foreach (var item in items)
        {
            cancel.ThrowIfCancellationRequested();
            string name = Path.GetFileName(item.Newer.Path);
            try
            {
                if (item.Newer.OnlineOnly)
                {
                    say?.Invoke("Downloading " + name + " through Desktop Connector");
                    if (same(item.Newer.Path, item.Current.Path)) { o.Same++; continue; }
                }
                say?.Invoke("Copying " + name);
                Apply(root, state, item, now);
                saved?.Invoke(); o.Updated++;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { o.Failed.Add(name + ": " + ex.Message); }
        }
        return o;
    }

    /// <summary>Puts the archived copy back (the replaced one is archived again, so undo can itself be undone by hand).</summary>
    public static void Undo(string root, ProjectState state, UpdateRecord record, DateTime now)
    {
        string target = ProjectPaths.Full(record.Model, root), archived = ProjectPaths.Full(record.Archive, root);
        if (!File.Exists(archived)) throw new FileNotFoundException("The archived copy is gone: " + archived);
        string again = Path.Combine(root, "_Archive", "Organizer", now.ToString("yyyyMMdd-HHmmss") + "-undone", record.Model);
        Directory.CreateDirectory(Path.GetDirectoryName(again)!);
        if (File.Exists(target)) File.Copy(target, again, false);
        Writable(target);
        File.Copy(archived, target, true);
        Writable(target);
        record.Undone = true;
    }

    /// <summary>Copies a new model into the clash folder and registers it. Never overwrites a file already there.</summary>
    public static ModelEntry Add(string root, ProjectState state, NewItem item, string folder, List<string> areas)
    {
        string relative = Path.Combine(folder, Path.GetFileName(item.File.Path));
        string target = ProjectPaths.Full(relative, root);
        if (!ProjectPaths.Inside(target, root)) throw new IOException("The folder is outside the clash folder: " + folder);
        if (File.Exists(target)) throw new IOException("A model with that name is already in " + folder + ".");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(item.File.Path, target, false);
        Writable(target);
        File.SetLastWriteTimeUtc(target, item.File.ModifiedUtc);
        var entry = new ModelEntry { Path = relative, Areas = Areas.All.Where(areas.Contains).ToList(), Source = item.File.Path };
        state.Models.Add(entry);
        return entry;
    }

    public static void LeaveOut(ProjectState state, NewItem item, string reason) =>
        state.LeftOut.Add(new LeftOut { Key = item.Key, Reason = reason });
}
