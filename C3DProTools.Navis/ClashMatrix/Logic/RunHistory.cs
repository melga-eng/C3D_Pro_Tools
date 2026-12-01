using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace C3DProTools.Navis.ClashMatrix
{
    public sealed class MatrixRunRow
    {
        public string Network { get; set; } = "";
        public string TestId { get; set; } = "";
        public string Test { get; set; } = "";
        public string Type { get; set; } = "";
        public double ToleranceMm { get; set; }
        /// <summary>Hidden items (HIDE set) shown for this test's run and hidden again: hidden items are left out of clash tests.</summary>
        public int ShownForRun { get; set; }
        public int Total { get; set; }
        public int New { get; set; }
        public int Active { get; set; }
        public int Reviewed { get; set; }
        public int Approved { get; set; }
        public int Resolved { get; set; }
        public double Seconds { get; set; }
        public string Error { get; set; } = "";
        public string PresentResultIds { get; set; } = "";
        public int? NewSincePrevious { get; set; }
        public int? ResolvedSincePrevious { get; set; }
        public string Comparison { get; set; } = "First successful run";
        public string PreviousRun { get; set; } = "";
    }
    public static class RunHistory
    {
        static readonly string[] Headers = { "Network", "Test ID", "Test", "Type", "Tolerance mm", "Total", "New", "Active", "Reviewed", "Approved", "Resolved", "Seconds", "Error", "Present result GUIDs", "New since previous", "Resolved since previous", "Comparison", "Previous run" };
        public static string Folder(string project, string nwf) => Path.Combine(ProjectFiles.DataFolder(project), "Run Reports", Path.GetFileNameWithoutExtension(nwf));
        public static string Write(string folder, IList<MatrixRunRow> rows)
        {
            Directory.CreateDirectory(folder);
            var previous = new Dictionary<string, Tuple<MatrixRunRow, string>>(StringComparer.Ordinal);
            foreach (string path in Directory.EnumerateFiles(folder, "Clash Run_*.csv").OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal))
            {
                foreach (var old in Read(path).Where(r => r.Error.Length == 0)) if (!previous.ContainsKey(old.TestId)) previous[old.TestId] = Tuple.Create(old, Path.GetFileName(path));
                if (rows.All(r => previous.ContainsKey(r.TestId))) break;
            }
            foreach (var row in rows)
            {
                if (row.Error.Length > 0) { row.Comparison = "Run failed — no comparison"; continue; }
                if (!previous.TryGetValue(row.TestId, out var old)) continue;
                row.PreviousRun = old.Item2;
                if (old.Item1.Type != row.Type || Math.Abs(old.Item1.ToleranceMm - row.ToleranceMm) > .000001)
                { row.Comparison = "Settings changed — no comparison"; continue; }
                Compare(row, old.Item1); row.Comparison = "Compared by result GUID";
            }
            string pathOut = Path.Combine(folder, "Clash Run_" + ProjectFiles.Stamp() + ".csv");
            CsvTable.Write(pathOut, new[] { Headers }.Concat(rows.Select(Values)));
            return pathOut;
        }
        public static void Compare(MatrixRunRow current, MatrixRunRow previous)
        {
            var now = new HashSet<string>(MatrixDefinition.Keys(current.PresentResultIds)); var old = new HashSet<string>(MatrixDefinition.Keys(previous.PresentResultIds));
            current.NewSincePrevious = now.Except(old).Count(); current.ResolvedSincePrevious = old.Except(now).Count();
        }
        public static List<MatrixRunRow> Read(string path)
        {
            var rows = CsvTable.Read(path);
            if (rows.Count == 0 || !Headers.SequenceEqual(rows[0])) return new List<MatrixRunRow>(); // legacy runner files have no result identities.
            return rows.Skip(1).Select(r => new MatrixRunRow { Network = r[0], TestId = r[1], Test = r[2], Type = r[3], ToleranceMm = double.Parse(r[4], CultureInfo.InvariantCulture), Total = int.Parse(r[5]), New = int.Parse(r[6]), Active = int.Parse(r[7]), Reviewed = int.Parse(r[8]), Approved = int.Parse(r[9]), Resolved = int.Parse(r[10]), Seconds = double.Parse(r[11], CultureInfo.InvariantCulture), Error = r[12], PresentResultIds = r[13], NewSincePrevious = r[14].Length == 0 ? (int?)null : int.Parse(r[14]), ResolvedSincePrevious = r[15].Length == 0 ? (int?)null : int.Parse(r[15]), Comparison = r[16], PreviousRun = r[17] }).ToList();
        }
        static string[] Values(MatrixRunRow r) => new[] { r.Network, r.TestId, r.Test, r.Type, r.ToleranceMm.ToString("0.###", CultureInfo.InvariantCulture), r.Total.ToString(), r.New.ToString(), r.Active.ToString(), r.Reviewed.ToString(), r.Approved.ToString(), r.Resolved.ToString(), r.Seconds.ToString("0.0", CultureInfo.InvariantCulture), r.Error, r.PresentResultIds, r.NewSincePrevious?.ToString() ?? "", r.ResolvedSincePrevious?.ToString() ?? "", r.Comparison, r.PreviousRun };
        public static void Export(string path, IList<MatrixRunRow> rows)
        {
            WorkbookTables.Write(path, new[] {
                new WorkbookTable("By Network", new[] { "Network", "Tests", "Errors", "Present clashes", "Reviewed", "Approved", "Resolved", "New since previous", "Resolved since previous", "Comparison" },
                    rows.GroupBy(r => r.Network).Select(g => new[] { g.Key, g.Count().ToString(), g.Count(r => r.Error.Length > 0).ToString(), g.Sum(r => r.Total - r.Resolved).ToString(), g.Sum(r => r.Reviewed).ToString(), g.Sum(r => r.Approved).ToString(), g.Sum(r => r.Resolved).ToString(), g.All(r => r.NewSincePrevious.HasValue) ? g.Sum(r => r.NewSincePrevious.Value).ToString() : "n.a.", g.All(r => r.ResolvedSincePrevious.HasValue) ? g.Sum(r => r.ResolvedSincePrevious.Value).ToString() : "n.a.", g.All(r => r.NewSincePrevious.HasValue) ? "Comparable runs" : "See per-test comparison; first run, changed settings or failures" }), new[] { 24d, 12, 12, 22, 15, 15, 15, 24, 28, 70 }),
                new WorkbookTable("By Test", Headers.Where((h, i) => i != 13), rows.Select(r => Values(r).Where((v, i) => i != 13).ToArray()), new[] { 22d, 42, 65, 14, 18, 12, 12, 12, 14, 14, 14, 14, 55, 24, 28, 48, 50 })
            });
        }
    }
    /// <summary>The simple Run window (2026-11-27): which network a clash test belongs to, from its name alone, so a run needs no Excel.</summary>
    public static class TestNames
    {
        public const string Other = "Other tests";
        /// <summary>"04 ICT | A_ICT vs PR-Storm Drainage" is network "04 ICT"; a name without " | " is <see cref="Other"/>.</summary>
        public static string NetworkOf(string name)
        {
            int at = (name ?? "").IndexOf(" | ", StringComparison.Ordinal);
            return at > 0 ? name.Substring(0, at).Trim() : Other;
        }

        public const string NoArea = "No area";
        /// <summary>NWC Organizer ends each test name with its project area: "01 MV | B_MV vs LV [North]" is area "North".
        /// A name without a trailing [..] is <see cref="NoArea"/> (tests set up from the Central clash matrix).</summary>
        public static string AreaOf(string name)
        {
            string n = (name ?? "").TrimEnd();
            int open = n.LastIndexOf(" [", StringComparison.Ordinal);
            if (!n.EndsWith("]", StringComparison.Ordinal) || open < 0) return NoArea;
            string area = n.Substring(open + 2, n.Length - open - 3).Trim();
            // Letters only: the Central matrix's own "[CLR 300mm]" tag is a clearance, not an area.
            return area.Length == 0 || !area.All(char.IsLetter) ? NoArea : area;
        }

        /// <summary>NWC Organizer tags the IFC copy of a test (2026-11-30, your request): "01 MV | B_MV vs PR-AGL Secondary [IFC] [Central]".
        /// It tests the JCB (IFC) proposed-utility models instead of the FCC (latest) ones. Only tests whose models differ get a copy.</summary>
        public const string IfcTag = " [IFC]";
        public static bool IsIfc(string name) => (name ?? "").IndexOf(IfcTag, StringComparison.Ordinal) >= 0;

        /// <summary>A test name without its [IFC] tag and clearance value: "x [CLR 500mm] [IFC] [North]" is "x [CLR] [North]".</summary>
        public static string Logical(string name) => System.Text.RegularExpressions.Regex.Replace((name ?? "").Replace(IfcTag, ""), @" \[CLR [0-9.,]+mm\]", " [CLR]");

        /// <summary>The tests to run for latest models (every test without [IFC]) or for IFC models (each test's [IFC] copy when it
        /// has one, otherwise the test itself: a utility with no JCB model uses its FCC model, your rule 2026-11-30).</summary>
        public static List<T> ForModels<T>(IEnumerable<T> tests, Func<T, string> name, bool ifc)
        {
            var all = tests.ToList();
            if (!ifc) return all.Where(t => !IsIfc(name(t))).ToList();
            // Paired without the clearance value: a setup may give the IFC copy another clearance (review finding 2026-12-01).
            var copied = new HashSet<string>(all.Select(name).Where(IsIfc).Select(Logical), StringComparer.Ordinal);
            return all.Where(t => IsIfc(name(t)) || !copied.Contains(Logical(name(t)))).ToList();
        }

        /// <summary>Areas in project order (North, Central, South), then any others, then <see cref="NoArea"/>.</summary>
        public static List<string> AreasInOrder(IEnumerable<string> areas)
        {
            string[] known = { "North", "Central", "South" };
            int Rank(string a) { int i = Array.FindIndex(known, k => k.Equals(a, StringComparison.OrdinalIgnoreCase)); return a == NoArea ? 99 : i >= 0 ? i : 50; }
            return areas.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Rank).ThenBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
    public sealed class MatrixRunOptions
    {
        public List<string> Networks { get; set; } = new List<string>();
        public bool Hard { get; set; } = true;
        public bool Clearance { get; set; } = true;
        public string Priorities { get; set; } = "ABC";
        public bool Matches(string name, bool clearance)
        {
            int at = (name ?? "").IndexOf(" | ", StringComparison.Ordinal);
            if (at <= 0 || name.Length < at + 5) return false;
            string net = name.Substring(0, at), p = name.Substring(at + 3, 1);
            return Networks.Any(n => n == "*" || n.Equals(net, StringComparison.OrdinalIgnoreCase) || net.Split(' ').Any(w => w.Equals(n, StringComparison.OrdinalIgnoreCase))) && (clearance ? Clearance : Hard) && Priorities.Contains(p) && "ABC".Contains(p);
        }
    }
}
