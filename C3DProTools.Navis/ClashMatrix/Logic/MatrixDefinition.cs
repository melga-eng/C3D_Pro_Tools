using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Navis.ClashMatrix
{
    public sealed class MatrixSet
    {
        public string Key { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Name { get; set; } = "";
        public string Property { get; set; } = "SRC";
        public string Patterns { get; set; } = "";
        public string Flexibility { get; set; } = "B";
        public string Description { get; set; } = "";
    }
    public sealed class MatrixNetwork
    {
        public string SetKey { get; set; } = "";
        public string Number { get; set; } = "";
        public string Name { get; set; } = "";
        public string Family { get; set; } = "";
        public string Label => Number + " " + Name;
    }
    public sealed class MatrixTarget
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string SetKeys { get; set; } = "";
        public string Flexibility { get; set; } = "B";
        public double? ClearanceMm { get; set; }
        public string ClearanceStatus { get; set; } = "";
    }
    public sealed class MatrixRule
    {
        public string Pair { get; set; } = "";
        public string Priority { get; set; } = "";
        public double ToleranceMm { get; set; }
    }
    public sealed class MatrixOverride
    {
        public string TestId { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public string Priority { get; set; } = "";
        public double? ValueMm { get; set; }
        public string Note { get; set; } = "";
    }
    public sealed class MatrixTest
    {
        public string Id { get; set; }
        public string Network { get; set; }
        public string Name { get; set; }
        public string Priority { get; set; }
        public string Partner { get; set; }
        public string[] SideA { get; set; }
        public string[] SideB { get; set; }
        public bool Clearance { get; set; }
        public double ValueMm { get; set; }
        public string Note { get; set; }
    }
    public sealed class MatrixDefinition
    {
        public List<MatrixSet> Sets { get; } = new List<MatrixSet>();
        public List<MatrixNetwork> Networks { get; } = new List<MatrixNetwork>();
        public List<MatrixTarget> Targets { get; } = new List<MatrixTarget>();
        public List<MatrixRule> Rules { get; } = new List<MatrixRule>();
        public List<MatrixOverride> Overrides { get; } = new List<MatrixOverride>();
        public double PowerTelecomMm { get; set; } = 300;
        public string PowerTelecomStatus { get; set; } = "Provisional";

        public static string[] Keys(string text) => (text ?? "").Split(';').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
        public void Validate()
        {
            Require(Sets.Count > 0 && Networks.Count > 0 && Rules.Count > 0, "The matrix needs search sets, networks and priority rules.");
            Unique(Sets.Select(s => s.Key), "set key"); Unique(Networks.Select(s => s.SetKey), "network key");
            Unique(Networks.Select(s => s.Label), "network label"); Unique(Targets.Select(s => s.Key), "target key");
            Unique(Rules.Select(s => s.Pair), "priority rule"); Unique(Overrides.Select(s => s.TestId), "override test ID");
            Unique(Sets.Select(s => s.Folder + "/" + Stem(s.Name)), "search set location/name");
            var keys = new HashSet<string>(Sets.Select(s => s.Key), StringComparer.Ordinal);
            foreach (var s in Sets)
            {
                Require(!string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrWhiteSpace(s.Folder), "A search set needs a folder and name: " + s.Key);
                Require(new[] { "SRC", "LAYER", "NAME" }.Contains(s.Property), "Unknown search property for " + s.Key + ": " + s.Property);
                Require(new[] { "A", "B", "C", "A*", "-" }.Contains(s.Flexibility), "Unknown flexibility for " + s.Key);
                SearchPatterns.Parse(s.Patterns);
            }
            foreach (var n in Networks)
            {
                Require(keys.Contains(n.SetKey), "Network refers to missing set " + n.SetKey);
                Require(Regex.IsMatch(n.Number, @"^\d{2}$") && n.Name.Length > 0 && !n.Name.Contains(" | "), "Network needs a two digit number and a name: " + n.SetKey);
                Require(n.Family == "Power" || n.Family == "Telecom", "Network family must be Power or Telecom: " + n.Name);
                Require(Sets.Single(s => s.Key == n.SetKey).Flexibility != "-", "A network cannot be reference only: " + n.Name);
            }
            foreach (var t in Targets)
            {
                Require(t.Name.Length > 0 && Keys(t.SetKeys).Length > 0 && Keys(t.SetKeys).All(keys.Contains), "Target has an empty or unknown set: " + t.Name);
                Require(new[] { "A", "B", "C", "A*" }.Contains(t.Flexibility), "Unknown target flexibility: " + t.Name);
                Require(!t.ClearanceMm.HasValue || ValidNumber(t.ClearanceMm.Value), "Invalid clearance for " + t.Name);
                Require(!t.ClearanceMm.HasValue || t.ClearanceStatus == "Provisional" || t.ClearanceStatus == "Approved", "Clearance status must be Provisional or Approved: " + t.Name);
            }
            foreach (var r in Rules)
                Require(new[] { "AA", "AB", "AC", "BB", "BC", "CC", "A*" }.Contains(r.Pair) && new[] { "A", "B", "C" }.Contains(r.Priority) && ValidNumber(r.ToleranceMm), "Invalid priority rule: " + r.Pair);
            Require(ValidNumber(PowerTelecomMm) && (PowerTelecomStatus == "Provisional" || PowerTelecomStatus == "Approved"), "Invalid power / telecom clearance or status.");
            foreach (var o in Overrides)
                Require((o.Priority.Length == 0 || new[] { "A", "B", "C" }.Contains(o.Priority)) && (!o.ValueMm.HasValue || ValidNumber(o.ValueMm.Value)), "Invalid override: " + o.TestId);
        }
        static bool ValidNumber(double v) => v >= 0 && !double.IsNaN(v) && !double.IsInfinity(v);
        static void Unique(IEnumerable<string> values, string label)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string v in values) Require(!string.IsNullOrWhiteSpace(v) && seen.Add(v), "Empty or duplicate " + label + ": " + v);
        }
        public static string Stem(string s) { int i = s.IndexOf(" (", StringComparison.Ordinal); return (i > 0 ? s.Substring(0, i) : s).Trim(); }
        public static string TestStem(string s) => Regex.Replace(Regex.Replace(s ?? "", @"(?<= \| )[ABC]_", ""), @" \[CLR [\d.,]+mm\]$", " [CLR]");

        public List<MatrixTest> Generate()
        {
            Validate();
            var tests = new List<MatrixTest>();
            var sets = Sets.ToDictionary(s => s.Key);
            foreach (var n in Networks)
            {
                foreach (var other in Networks.Where(x => x.SetKey != n.SetKey))
                    Add(tests, n, "DRY:" + other.SetKey, "DRY-" + other.Name, new[] { other.SetKey }, sets[other.SetKey].Flexibility, false, null, "");
                foreach (var t in Targets)
                    Add(tests, n, "TARGET:" + t.Key, t.Name, Keys(t.SetKeys), t.Flexibility, false, null, "");
                foreach (var t in Targets.Where(t => t.ClearanceMm.HasValue))
                    Add(tests, n, "TARGET:" + t.Key, t.Name, Keys(t.SetKeys), t.Flexibility, true, t.ClearanceMm, t.ClearanceStatus);
                foreach (var other in Networks.Where(x => x.Family != n.Family))
                    Add(tests, n, "DRY:" + other.SetKey, "DRY-" + other.Name, new[] { other.SetKey }, sets[other.SetKey].Flexibility, true, PowerTelecomMm, PowerTelecomStatus);
            }
            var ids = new HashSet<string>(tests.Select(t => t.Id));
            foreach (var o in Overrides) Require(ids.Contains(o.TestId), "Override refers to an unknown test: " + o.TestId);
            tests.RemoveAll(t => Overrides.Any(o => o.TestId == t.Id && !o.Enabled));
            Unique(tests.Select(t => t.Name), "test name");
            Unique(tests.Select(t => TestStem(t.Name)), "logical test name (priority and clearance value do not identify different tests)");
            return tests;
        }
        void Add(List<MatrixTest> tests, MatrixNetwork n, string partnerId, string partner, string[] sideB, string flexibility, bool clearance, double? value, string note)
        {
            string f1 = Sets.Single(s => s.Key == n.SetKey).Flexibility;
            string pair = f1.Contains("*") || flexibility.Contains("*") ? "A*" : new string((f1 + flexibility).OrderBy(c => c).ToArray());
            var rule = Rules.SingleOrDefault(r => r.Pair == pair) ?? throw new InvalidDataException("Missing priority rule: " + pair);
            string id = n.SetKey + "|" + (clearance ? "CLR" : "HARD") + "|" + partnerId;
            var change = Overrides.SingleOrDefault(o => o.TestId == id);
            string priority = change != null && change.Priority.Length > 0 ? change.Priority : rule.Priority;
            double mm = change?.ValueMm ?? value ?? rule.ToleranceMm;
            string name = n.Label + " | " + priority + "_" + n.Name + " vs " + partner;
            if (clearance) name += " [CLR " + mm.ToString("0.###", CultureInfo.InvariantCulture) + "mm]";
            tests.Add(new MatrixTest { Id = id, Network = n.Label, Name = name, Priority = priority, Partner = partner, SideA = new[] { n.SetKey }, SideB = sideB, Clearance = clearance, ValueMm = mm, Note = string.Join("; ", new[] { note, change?.Note }.Where(x => !string.IsNullOrEmpty(x))) });
        }
        public static MatrixDefinition ReadSeed(string text)
        {
            var m = new MatrixDefinition(); int target = 0;
            foreach (string line in text.Split('\n').Where(l => l.Trim().Length > 0 && !l.StartsWith("#")))
            {
                string[] f = line.TrimEnd('\r').Split('\t');
                switch (f[0])
                {
                    case "SET": m.Sets.Add(new MatrixSet { Key = f[1], Folder = f[2], Name = f[3], Property = f[4], Patterns = f[5], Flexibility = f[6], Description = f[7] }); break;
                    case "NETWORK": m.Networks.Add(new MatrixNetwork { SetKey = f[1], Number = f[2], Name = f[3], Family = f[4] }); break;
                    case "TARGET": m.Targets.Add(new MatrixTarget { Key = "T" + (++target).ToString("00"), Name = f[1], SetKeys = f[2], Flexibility = f[3], ClearanceMm = f[4].Length == 0 ? (double?)null : double.Parse(f[4], CultureInfo.InvariantCulture), ClearanceStatus = f[5] }); break;
                    case "RULE": m.Rules.Add(new MatrixRule { Pair = f[1], Priority = f[2], ToleranceMm = double.Parse(f[3], CultureInfo.InvariantCulture) }); break;
                    case "POWER-TELECOM": m.PowerTelecomMm = double.Parse(f[1], CultureInfo.InvariantCulture); m.PowerTelecomStatus = f[2]; break;
                }
            }
            m.Generate(); return m;
        }
    }
    public sealed class SearchPatterns
    {
        public string[] Includes { get; private set; }
        public string[] ExcludedLayers { get; private set; }
        public static SearchPatterns Parse(string text)
        {
            string[] parts = (text ?? "").Split(new[] { "|!" }, StringSplitOptions.None);
            if (parts.Length > 2 || parts[0].Contains("|") || (parts.Length > 1 && parts[1].Contains("|"))) throw new InvalidDataException("Invalid search pattern: " + text);
            var inc = MatrixDefinition.Keys(parts[0]);
            if (inc.Length == 0) throw new InvalidDataException("A search pattern needs at least one include.");
            return new SearchPatterns { Includes = inc, ExcludedLayers = parts.Length > 1 ? MatrixDefinition.Keys(parts[1]) : new string[0] };
        }
    }
}
