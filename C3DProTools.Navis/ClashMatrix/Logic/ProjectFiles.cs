using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace C3DProTools.Navis.ClashMatrix
{
    public static class CsvTable
    {
        public static string Escape(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
        public static void Write(string path, IEnumerable<IEnumerable<string>> rows)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllText(path, string.Join("\r\n", rows.Select(r => string.Join(",", r.Select(Escape)))) + "\r\n", new UTF8Encoding(true));
        }
        public static List<string[]> Read(string path)
        {
            string text = File.ReadAllText(path); var rows = new List<string[]>(); var row = new List<string>(); var cell = new StringBuilder(); bool quote = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"') { if (quote && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else quote = !quote; }
                else if (c == ',' && !quote) { row.Add(cell.ToString()); cell.Clear(); }
                else if ((c == '\n' || c == '\r') && !quote)
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(cell.ToString()); cell.Clear(); if (row.Any(s => s.Length > 0)) rows.Add(row.ToArray()); row.Clear();
                }
                else cell.Append(c);
            }
            if (quote) throw new InvalidDataException("An unclosed CSV quote was found: " + path);
            if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
            return rows;
        }
    }
    public static class ProjectFiles
    {
        public const string RegisterName = "Model Register (source of each copy).csv";
        public static string DataFolder(string project) => Path.Combine(Path.GetFullPath(project), "00-Clash Matrix");
        public static bool Inside(string path, string root)
        {
            string full = Path.GetFullPath(path), parent = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full.Equals(parent, StringComparison.OrdinalIgnoreCase) || full.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        public static string Relative(string path, string root)
        {
            if (!Inside(path, root)) throw new InvalidDataException("Path is outside the clash project: " + path);
            return Path.GetFullPath(path).Substring(Path.GetFullPath(root).TrimEnd('\\', '/').Length).TrimStart('\\', '/');
        }
        public static string SafeDestination(string project, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) throw new InvalidDataException("Choose a relative destination inside the clash project.");
            string root = Path.GetFullPath(project), full = Path.GetFullPath(Path.Combine(root, relative));
            if (!Inside(full, root) || full.Equals(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Destination leaves the clash project: " + relative);
            for (string p = Path.GetDirectoryName(full); p != null && Inside(p, root); p = Path.GetDirectoryName(p))
                if (Directory.Exists(p) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("A destination folder is a link: " + p);
            if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("A destination is a link: " + full);
            return full;
        }
        public static string Hash(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
        public static string Backup(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Save the NWF before changing matrix settings; its saved file is needed for the backup.", path);
            string dest = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + "_backup_" + Stamp() + Path.GetExtension(path));
            File.Copy(path, dest, false); return dest;
        }
        public static string Stamp() => DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
    }
    public sealed class RegisterEntry
    {
        public string Folder { get; set; } = "";
        public string File { get; set; } = "";
        public string SizeMB { get; set; } = "";
        public string SourceDate { get; set; } = "";
        public string Source { get; set; } = "";
        public string RelativePath => Path.Combine(Folder, File);
        public string DocumentKey => ModelScanner.Key(Source).Length > 0 ? ModelScanner.Key(Source) : ModelScanner.Key(File);
        public static List<RegisterEntry> Read(string project)
        {
            string path = Path.Combine(ProjectFiles.DataFolder(project), ProjectFiles.RegisterName);
            if (!System.IO.File.Exists(path)) return new List<RegisterEntry>();
            var rows = CsvTable.Read(path);
            if (rows.Count == 0 || !new[] { "Folder", "File", "SizeMB", "SourceDate", "Source" }.SequenceEqual(rows[0])) throw new InvalidDataException("Unexpected model register columns: " + path);
            return rows.Skip(1).Select(r => r.Length == 5 ? new RegisterEntry { Folder = r[0], File = r[1], SizeMB = r[2], SourceDate = r[3], Source = r[4] } : throw new InvalidDataException("Incomplete model register row.")).ToList();
        }
        public static void Write(string project, IEnumerable<RegisterEntry> entries)
        {
            string path = Path.Combine(ProjectFiles.DataFolder(project), ProjectFiles.RegisterName);
            if (System.IO.File.Exists(path)) ProjectFiles.Backup(path);
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            CsvTable.Write(temp, new[] { new[] { "Folder", "File", "SizeMB", "SourceDate", "Source" } }.Concat(entries.Select(r => new[] { r.Folder, r.File, r.SizeMB, r.SourceDate, r.Source })));
            if (System.IO.File.Exists(path)) System.IO.File.Replace(temp, path, null); else System.IO.File.Move(temp, path);
        }
    }
    public sealed class ModelProfile
    {
        public string Path { get; set; } = "";
        public List<string> Sources { get; set; } = new List<string>();
        public List<string> Layers { get; set; } = new List<string>();
        public int Geometry { get; set; }
        public string Error { get; set; } = "";
        public static void Write(string path, IEnumerable<ModelProfile> profiles)
        {
            var models = profiles.Select(p => new XElement("Model", new XAttribute("Path", p.Path), new XAttribute("Geometry", p.Geometry), new XAttribute("Error", p.Error ?? ""), p.Sources.Select(s => new XElement("Source", s)), p.Layers.Select(s => new XElement("Layer", s))));
            new XDocument(new XElement("Profiles", models)).Save(path);
        }
        public static List<ModelProfile> Read(string path) => XDocument.Load(path).Root.Elements("Model").Select(e => new ModelProfile { Path = (string)e.Attribute("Path"), Geometry = (int)e.Attribute("Geometry"), Error = (string)e.Attribute("Error") ?? "", Sources = e.Elements("Source").Select(x => x.Value).ToList(), Layers = e.Elements("Layer").Select(x => x.Value).ToList() }).ToList();
    }
    public sealed class ModelCandidate
    {
        public bool Use { get; set; }
        public string Decision { get; set; } = "";
        public string Document { get; set; } = "";
        public string Current { get; set; } = "";
        public string Candidate { get; set; } = "";
        public DateTime ExportDate { get; set; }
        public string Destination { get; set; } = "";
        public string Note { get; set; } = "";
        public string InternalSources { get; set; } = "Not inspected";
        public string CandidateHash { get; set; } = "";
        public string CurrentHash { get; set; } = "";
        public bool Inspected { get; set; }
        public bool Blocked { get; set; }
    }
    public sealed class ScanResult
    {
        public List<ModelCandidate> Candidates { get; } = new List<ModelCandidate>();
        public List<string> Issues { get; } = new List<string>();
        public List<string> Drawings { get; } = new List<string>();
    }
    public static class ModelScanner
    {
        // MVDB is a tested legacy number. Other document numbers contain six digits.
        static readonly Regex DocumentPattern = new Regex(@"(?<doc>[A-Z]{2}\d{11}[A-Z]-[A-Z]\d{5}-(?<origin>[A-Z]{3})-[A-Z]{2}-MOD-(?<discipline>[A-Z]{2})-[A-Z]{2}-(?<number>\d{6}|MVDB))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        public static string DocumentNumber(string path) => DocumentPattern.Match(System.IO.Path.GetFileName(path ?? "")).Value.ToUpperInvariant();
        public static string Key(string path)
        {
            var m = DocumentPattern.Match(System.IO.Path.GetFileName(path ?? ""));
            return m.Success ? (m.Groups["origin"].Value + "-" + m.Groups["discipline"].Value + "-" + m.Groups["number"].Value).ToUpperInvariant() : "";
        }
        public static ScanResult Scan(string root, string project, Action<string> progress = null)
        {
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            if (ProjectFiles.Inside(root, project)) throw new InvalidDataException("Choose the source model folders, outside the clash project.");
            var result = new ScanResult(); var files = new List<FileInfo>(); var pending = new Stack<string>(); pending.Push(Path.GetFullPath(root));
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                if (ProjectFiles.Inside(dir, project) || Path.GetFileName(dir).Equals("_Archive", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir)) if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) pending.Push(sub);
                    foreach (string path in Directory.EnumerateFiles(dir))
                    {
                        string ext = Path.GetExtension(path).ToLowerInvariant();
                        if (ext == ".dwg" && !(Path.GetFileNameWithoutExtension(path).EndsWith("_Cleaned", StringComparison.OrdinalIgnoreCase) && path.IndexOf("Electrical & Earthing Details", StringComparison.OrdinalIgnoreCase) >= 0)) result.Drawings.Add(path);
                        else if (ext == ".nwc" || ext == ".nwd") files.Add(new FileInfo(path));
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { result.Issues.Add("Could not scan " + dir + ": " + ex.Message); }
            }
            var register = RegisterEntry.Read(project);
            var byKey = files.Where(f => Key(f.Name).Length > 0).GroupBy(f => Key(f.Name)).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).ToList());
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string Hash(string p) { if (!hashes.TryGetValue(p, out string h)) hashes[p] = h = ProjectFiles.Hash(p); return h; }
            var registeredKeys = new HashSet<string>(register.Select(r => r.DocumentKey));
            foreach (var entry in register)
            {
                string current = ProjectFiles.SafeDestination(project, entry.RelativePath), key = entry.DocumentKey;
                if (!byKey.TryGetValue(key, out var candidates)) { result.Issues.Add("No source export found for " + entry.File); continue; }
                foreach (var file in candidates)
                {
                    progress?.Invoke(file.FullName);
                    var row = new ModelCandidate { Document = key, Current = current, Candidate = file.FullName, Destination = entry.RelativePath, ExportDate = file.LastWriteTime, Decision = "Review update" };
                    try
                    {
                        row.CandidateHash = Hash(file.FullName); row.CurrentHash = File.Exists(current) ? Hash(current) : "";
                        DateTime baseline = File.Exists(current) ? File.GetLastWriteTime(current) : DateTime.MinValue;
                        if (DateTime.TryParse(entry.SourceDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var registeredDate)) baseline = registeredDate;
                        if (row.CandidateHash == row.CurrentHash) row.Decision = "Same content";
                        else if (file.LastWriteTime < baseline) row.Decision = "Older export";
                        else if (file.LastWriteTime == baseline) { row.Decision = "Same date, different content"; row.Note = "The download date does not establish which export is newer."; }
                        else if (row.CurrentHash.Length == 0) row.Decision = "Restore missing model";
                        var sameDate = candidates.Where(f => f.LastWriteTimeUtc == file.LastWriteTimeUtc).ToList();
                        if (sameDate.Any(f => Hash(f.FullName) != row.CandidateHash)) row.Note += " Multiple exports have the same date but different contents; choose explicitly.";
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { row.Decision = "Unreadable"; row.Note = ex.Message; row.Blocked = true; }
                    result.Candidates.Add(row);
                }
                var drawings = result.Drawings.Where(p => Key(p) == key).ToList();
                if (drawings.Count > 0 && drawings.Max(File.GetLastWriteTimeUtc) > candidates.Max(f => f.LastWriteTimeUtc)) result.Issues.Add("Re-export needed: DWG is newer than NWC — " + key + " — " + drawings.OrderByDescending(File.GetLastWriteTimeUtc).First());
            }
            foreach (var group in byKey.Where(kv => !registeredKeys.Contains(kv.Key)))
            {
                // Present every distinct export candidate, so a later download cannot silently win over an older revision.
                foreach (var file in group.Value)
                {
                    var row = new ModelCandidate { Document = group.Key, Candidate = file.FullName, ExportDate = file.LastWriteTime, Decision = "Unregistered / possible renumber", Note = "Inspect sources and layers. Set a destination to add it; match an existing destination only after reviewing the split / renumbering." };
                    try { row.CandidateHash = Hash(file.FullName); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { row.Blocked = true; row.Note = ex.Message; }
                    result.Candidates.Add(row);
                }
            }
            foreach (var g in result.Candidates.Where(c => c.CandidateHash.Length > 0).GroupBy(c => c.CandidateHash).Where(g => g.Select(c => c.Candidate).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
                foreach (var row in g) row.Note += " Identical file content also at: " + string.Join("; ", g.Select(c => c.Candidate).Where(p => p != row.Candidate).Distinct(StringComparer.OrdinalIgnoreCase));
            return result;
        }
        public static void ApplyProfiles(ScanResult scan, IEnumerable<ModelProfile> profiles, IEnumerable<ModelProfile> current)
        {
            var byPath = profiles.GroupBy(p => Path.GetFullPath(p.Path), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var live = current.ToList();
            foreach (var row in scan.Candidates)
            {
                if (!byPath.TryGetValue(Path.GetFullPath(row.Candidate), out var p)) continue;
                row.Inspected = p.Error.Length == 0 && p.Geometry > 0;
                row.InternalSources = string.Join("; ", p.Sources);
                if (!row.Inspected) { row.Blocked = true; row.Note += " Inspection failed or has no geometry: " + p.Error; continue; }
                var sourceKeys = p.Sources.Select(Key).Where(k => k.Length > 0).Distinct().ToList();
                if (sourceKeys.Count == 1 && sourceKeys[0] != row.Document)
                { row.Note += " Filename identifies " + row.Document + " but its internal DWG identifies " + sourceKeys[0] + ". Excluded from Sync; use the export with the correct document identity."; row.Decision = "Misnamed model — review"; row.Blocked = true; }
                foreach (var old in live.Where(x => !x.Path.Equals(row.Current, StringComparison.OrdinalIgnoreCase)))
                {
                    if (p.Sources.Count > 0 && new HashSet<string>(p.Sources, StringComparer.OrdinalIgnoreCase).SetEquals(old.Sources)) row.Note += " Same internal source as " + Path.GetFileName(old.Path) + "; compare geometry and export date.";
                    if (p.Layers.Count > 0 && old.Layers.Count > 0 && Key(old.Path) != row.Document)
                    {
                        double overlap = p.Layers.Intersect(old.Layers, StringComparer.OrdinalIgnoreCase).Count() / (double)Math.Max(p.Layers.Count, old.Layers.Count);
                        if (overlap >= .7 && p.Geometry >= old.Geometry * .5 && p.Geometry <= old.Geometry * 2) row.Note += " Possible renumber / split of " + Path.GetFileName(old.Path) + " (layers " + (overlap * 100).ToString("0") + "%, geometry " + old.Geometry + " → " + p.Geometry + ").";
                    }
                }
                // A formerly combined model may now be two exports. Neither half alone has the old element count.
                var related = live.Where(x => SameDiscipline(row.Candidate, x.Path) && x.Geometry > 0 && x.Geometry < p.Geometry && x.Layers.Count > 0).ToList();
                for (int a = 0; a < related.Count; a++) for (int b = a + 1; b < related.Count; b++)
                {
                    int combined = related[a].Geometry + related[b].Geometry;
                    if (combined < p.Geometry * .9 || combined > p.Geometry * 1.1) continue;
                    var layers = related[a].Layers.Union(related[b].Layers, StringComparer.OrdinalIgnoreCase).ToList();
                    double overlap = p.Layers.Intersect(layers, StringComparer.OrdinalIgnoreCase).Count() / (double)Math.Max(p.Layers.Count, layers.Count);
                    double coverage = p.Layers.Intersect(layers, StringComparer.OrdinalIgnoreCase).Count() / (double)Math.Max(1, p.Layers.Count);
                    if (overlap >= .7 && coverage >= .9) row.Note += " Possible combined / split relationship with " + Path.GetFileName(related[a].Path) + " + " + Path.GetFileName(related[b].Path) + " (combined geometry " + combined + ", candidate " + p.Geometry + "; layers " + (overlap * 100).ToString("0") + "%).";
                }
            }
        }
        static bool SameDiscipline(string a, string b)
        {
            string ka = Key(a), kb = Key(b); int at = ka.LastIndexOf('-'), bt = kb.LastIndexOf('-');
            return at > 0 && bt > 0 && ka.Substring(0, at) == kb.Substring(0, bt);
        }
    }
    public static class ModelSync
    {
        public static List<ModelCandidate> Validate(string project, IEnumerable<ModelCandidate> source)
        {
            var rows = source.Where(r => r.Use).ToList();
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
            {
                if (!r.Inspected || r.Blocked) throw new InvalidDataException("Inspect this candidate successfully before syncing: " + r.Candidate);
                string destination = ProjectFiles.SafeDestination(project, r.Destination);
                if (!new[] { ".nwc", ".nwd" }.Contains(Path.GetExtension(destination).ToLowerInvariant()) || Path.GetFileNameWithoutExtension(destination) != ModelScanner.DocumentNumber(destination)) throw new InvalidDataException("Use a fixed document-number NWC/NWD filename: " + r.Destination);
                if (!destinations.Add(destination)) throw new InvalidDataException("Choose only one replacement for " + r.Destination);
                if (ProjectFiles.Inside(r.Candidate, project)) throw new InvalidDataException("The candidate must be outside the clash project.");
                if (ProjectFiles.Hash(r.Candidate) != r.CandidateHash) throw new IOException("The candidate changed after inspection. Scan and inspect it again: " + r.Candidate);
            }
            return rows;
        }
        /// <summary>Only explicitly checked rows. Originals stay in the source folders; overwritten project files are archived.</summary>
        public static List<string> Apply(string project, IEnumerable<ModelCandidate> source)
        {
            var rows = Validate(project, source);
            var register = RegisterEntry.Read(project); var changes = new List<string>();
            string archive = Path.Combine(project, "_Archive", ProjectFiles.Stamp());
            foreach (var r in rows)
            {
                string dest = ProjectFiles.SafeDestination(project, r.Destination), staged = dest + ".sync-" + Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                try
                {
                    File.Copy(r.Candidate, staged, false);
                    if (ProjectFiles.Hash(staged) != r.CandidateHash) throw new IOException("The export changed while being copied: " + r.Candidate);
                    if (File.Exists(dest))
                    {
                        string old = ProjectFiles.SafeDestination(project, Path.Combine("_Archive", Path.GetFileName(archive), r.Destination)); Directory.CreateDirectory(Path.GetDirectoryName(old));
                        File.Replace(staged, dest, old); // OS replacement keeps the old file as the archive, even if refresh later fails.
                    }
                    else File.Move(staged, dest);
                    changes.Add(r.Destination + " ← " + r.Candidate);
                    File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(r.Candidate));
                    var entry = register.FirstOrDefault(e => e.RelativePath.Equals(r.Destination, StringComparison.OrdinalIgnoreCase));
                    if (entry == null) { entry = new RegisterEntry(); register.Add(entry); }
                    entry.Folder = Path.GetDirectoryName(r.Destination); entry.File = Path.GetFileName(r.Destination); entry.Source = r.Candidate;
                    entry.SizeMB = (new FileInfo(dest).Length / 1048576d).ToString("0.00", CultureInfo.InvariantCulture); entry.SourceDate = File.GetLastWriteTime(r.Candidate).ToString("yyyy-MM-dd HH:mm:ss");
                    RegisterEntry.Write(project, register); // persist each completed replacement, including a partially completed batch.
                }
                catch (Exception ex) { throw new ModelSyncFailure(changes, r.Destination, ex); }
                finally { if (File.Exists(staged)) File.Delete(staged); }
            }
            return changes;
        }
    }
    public sealed class ModelSyncFailure : IOException
    {
        public List<string> Completed { get; }
        public string Failed { get; }
        public ModelSyncFailure(IEnumerable<string> completed, string failed, Exception error)
            : base("Sync stopped at " + failed + ". Replaced files: " + (completed.Any() ? string.Join("; ", completed) : "none") + ". " + error.Message, error)
        { Completed = completed.ToList(); Failed = failed; }
    }
}
