#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace C3DProTools.Organizer.Protocol
{
    /// <summary>
    /// What NWC Organizer asks the background Navisworks to do, and what comes back. Plain XML, compiled into the organizer
    /// (.NET 10) and the Navisworks add-in (.NET Framework 4.8).
    /// </summary>
    public sealed class SetSpec
    {
        public string Id = "", Folder = "", Name = "", Property = "SRC", Patterns = "";
        /// <summary>Full paths of the models the search looks in; empty = every model (for FILES: an empty set).</summary>
        public List<string> Models = new List<string>();
    }

    public sealed class TestSpec
    {
        public string Name = "";
        public bool Clearance;
        public double ValueMm;
        public List<string> SetsA = new List<string>(), SetsB = new List<string>();
    }

    public sealed class BuildRequest
    {
        public string Output = "", Progress = "";
        public List<string> Models = new List<string>();
        public List<SetSpec> Sets = new List<SetSpec>();
        public List<TestSpec> Tests = new List<TestSpec>();

        public void Save(string path) => new XDocument(new XElement("Build",
            new XAttribute("Output", Output), new XAttribute("Progress", Progress),
            Models.Select(m => new XElement("Model", m)),
            Sets.Select(s => new XElement("Set", new XAttribute("Id", s.Id), new XAttribute("Folder", s.Folder), new XAttribute("Name", s.Name),
                new XAttribute("Property", s.Property), new XAttribute("Patterns", s.Patterns ?? ""), s.Models.Select(m => new XElement("Model", m)))),
            Tests.Select(t => new XElement("Test", new XAttribute("Name", t.Name), new XAttribute("Clearance", t.Clearance),
                new XAttribute("ValueMm", t.ValueMm.ToString(CultureInfo.InvariantCulture)),
                t.SetsA.Select(s => new XElement("A", s)), t.SetsB.Select(s => new XElement("B", s)))))).Save(path);

        public static BuildRequest Load(string path)
        {
            var root = XDocument.Load(path).Root;
            return new BuildRequest
            {
                Output = (string)root.Attribute("Output"), Progress = (string)root.Attribute("Progress") ?? "",
                Models = root.Elements("Model").Select(e => e.Value).ToList(),
                Sets = root.Elements("Set").Select(e => new SetSpec { Id = (string)e.Attribute("Id"), Folder = (string)e.Attribute("Folder"), Name = (string)e.Attribute("Name"), Property = (string)e.Attribute("Property"), Patterns = (string)e.Attribute("Patterns") ?? "", Models = e.Elements("Model").Select(m => m.Value).ToList() }).ToList(),
                Tests = root.Elements("Test").Select(e => new TestSpec { Name = (string)e.Attribute("Name"), Clearance = (bool)e.Attribute("Clearance"), ValueMm = double.Parse((string)e.Attribute("ValueMm"), CultureInfo.InvariantCulture), SetsA = e.Elements("A").Select(x => x.Value).ToList(), SetsB = e.Elements("B").Select(x => x.Value).ToList() }).ToList(),
            };
        }
    }

    public sealed class TestResult
    {
        public string Name = "";
        /// <summary>UTC; null when the test was never run.</summary>
        public DateTime? LastRunUtc;
        public int New, Active, Reviewed, Approved, Resolved;
        /// <summary>File names of the models each side picks.</summary>
        public List<string> ModelsA = new List<string>(), ModelsB = new List<string>();
    }

    /// <summary>The background Navisworks' answer: for a build, what was made and checked after reopening; for results, each test.</summary>
    public sealed class Report
    {
        public bool Ok;
        public string Error = "";
        public int Models, Sets, Tests;
        /// <summary>Tests with an empty side after reopening the saved NWF ("name: side A").</summary>
        public List<string> EmptyTests = new List<string>();
        /// <summary>Search sets that found nothing.</summary>
        public List<string> EmptySets = new List<string>();
        public List<string> ModelFiles = new List<string>();
        public List<TestResult> Results = new List<TestResult>();

        static string Date(DateTime? d) => d.HasValue ? d.Value.ToString("o", CultureInfo.InvariantCulture) : "";

        public void Save(string path) => new XDocument(new XElement("Report",
            new XAttribute("Ok", Ok), new XAttribute("Error", Error ?? ""), new XAttribute("Models", Models), new XAttribute("Sets", Sets), new XAttribute("Tests", Tests),
            EmptyTests.Select(s => new XElement("EmptyTest", s)), EmptySets.Select(s => new XElement("EmptySet", s)),
            ModelFiles.Select(s => new XElement("ModelFile", s)),
            Results.Select(r => new XElement("Result", new XAttribute("Name", r.Name), new XAttribute("LastRun", Date(r.LastRunUtc)),
                new XAttribute("New", r.New), new XAttribute("Active", r.Active), new XAttribute("Reviewed", r.Reviewed), new XAttribute("Approved", r.Approved), new XAttribute("Resolved", r.Resolved),
                r.ModelsA.Select(m => new XElement("A", m)), r.ModelsB.Select(m => new XElement("B", m)))))).Save(path);

        public static Report Load(string path)
        {
            var root = XDocument.Load(path).Root;
            DateTime? When(string s) => string.IsNullOrEmpty(s) ? (DateTime?)null : DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
            return new Report
            {
                Ok = (bool)root.Attribute("Ok"), Error = (string)root.Attribute("Error") ?? "",
                Models = (int)root.Attribute("Models"), Sets = (int)root.Attribute("Sets"), Tests = (int)root.Attribute("Tests"),
                EmptyTests = root.Elements("EmptyTest").Select(e => e.Value).ToList(), EmptySets = root.Elements("EmptySet").Select(e => e.Value).ToList(),
                ModelFiles = root.Elements("ModelFile").Select(e => e.Value).ToList(),
                Results = root.Elements("Result").Select(e => new TestResult
                {
                    Name = (string)e.Attribute("Name"), LastRunUtc = When((string)e.Attribute("LastRun")),
                    New = (int)e.Attribute("New"), Active = (int)e.Attribute("Active"), Reviewed = (int)e.Attribute("Reviewed"), Approved = (int)e.Attribute("Approved"), Resolved = (int)e.Attribute("Resolved"),
                    ModelsA = e.Elements("A").Select(x => x.Value).ToList(), ModelsB = e.Elements("B").Select(x => x.Value).ToList(),
                }).ToList(),
            };
        }
    }
}
