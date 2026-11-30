using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;

namespace C3DProTools.Navis.ClashMatrix
{
    /// <summary>Dialog-free operations. The ribbon and automation use the same implementation.</summary>
    public static class MatrixOperations
    {
        public static MatrixDefinition DefaultDefinition()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ClashMatrix.KSIA-Central.tsv"))
            using (var reader = new StreamReader(stream ?? throw new InvalidOperationException("The KSIA matrix template is missing from the add-in."))) return MatrixDefinition.ReadSeed(reader.ReadToEnd());
        }
        public static XElement Execute(Document doc, XElement settings)
        {
            string operation = (string)settings.Attribute("Operation") ?? "health";
            string project = (string)settings.Attribute("Project") ?? Path.GetDirectoryName(doc.FileName);
            string workbook = (string)settings.Attribute("Workbook") ?? Path.Combine(ProjectFiles.DataFolder(project), "ClashMatrix.xlsx");
            if (operation == "create")
            {
                if (File.Exists(workbook)) throw new IOException("The editable workbook already exists: " + workbook);
                MatrixWorkbook.Write(workbook, DefaultDefinition()); return new XElement("Created", new XAttribute("Path", workbook));
            }
            if (operation == "profile")
            {
                string path = (string)settings.Attribute("Output"); ModelProfile.Write(path, MatrixEngine.Profile(doc)); return new XElement("Profiled", new XAttribute("Path", path));
            }
            if (operation == "runtests")
            {
                // The Run Clash Tests window's run, without the window: the model's own tests of the chosen networks, no Excel.
                var nets = new HashSet<string>(MatrixDefinition.Keys((string)settings.Attribute("Networks") ?? "*"), StringComparer.OrdinalIgnoreCase);
                bool hard = (bool?)settings.Attribute("Hard") ?? true, clearance = (bool?)settings.Attribute("Clearance") ?? true;
                // Areas from NWC Organizer test names ("[North]"); "*" or nothing runs every area, as the window does with one area.
                var areas = new HashSet<string>(MatrixDefinition.Keys((string)settings.Attribute("Areas") ?? "*"), StringComparer.OrdinalIgnoreCase);
                var picked = MatrixEngine.AllTests(doc).Where(t => (nets.Contains("*") || nets.Contains(TestNames.NetworkOf(t.DisplayName))) &&
                                                                   (areas.Contains("*") || areas.Count == 0 || areas.Contains(TestNames.AreaOf(t.DisplayName))) &&
                                                                   t.TestType != Autodesk.Navisworks.Api.Clash.ClashTestType.Duplicate && (t.TestType == Autodesk.Navisworks.Api.Clash.ClashTestType.Clearance ? clearance : hard));
                // Models="IFC": each test's [IFC] copy where it has one (as the window's IFC choice); default latest models.
                var chosen = TestNames.ForModels(picked, t => t.DisplayName, (string)settings.Attribute("Models") == "IFC").Select(t => t.Guid).ToList();
                var rows = MatrixEngine.RunTests(doc, chosen);
                return new XElement("Run", new XAttribute("Tests", rows.Count), new XAttribute("Errors", rows.Count(r => r.Error.Length > 0)),
                    rows.Select(r => new XElement("Test", new XAttribute("Name", r.Test), new XAttribute("Network", r.Network), new XAttribute("Type", r.Type),
                        new XAttribute("Total", r.Total), new XAttribute("New", r.New), new XAttribute("Seconds", Math.Round(r.Seconds, 1)), new XAttribute("ShownForRun", r.ShownForRun), new XAttribute("Error", r.Error))));
            }
            MatrixEngine.RequireProject(doc, project);
            var matrix = MatrixWorkbook.Read(workbook);
            if (operation == "preview" || operation == "update")
            {
                var changes = operation == "update" ? MatrixEngine.Apply(doc, matrix, project) : MatrixEngine.Preview(doc, matrix, MatrixBindings.Read(MatrixBindings.PathFor(project, doc.FileName)));
                return new XElement("Changes", new XAttribute("Count", changes.Count(c => c.Action != "Keep orphan")), changes.Select(c => new XElement("Change", new XAttribute("Action", c.Action), new XAttribute("Kind", c.Kind), new XAttribute("Key", c.Key), new XAttribute("Name", c.Name), c.Detail)));
            }
            if (operation == "run")
            {
                var options = new MatrixRunOptions { Networks = MatrixDefinition.Keys((string)settings.Attribute("Networks") ?? "*").ToList(), Hard = (bool?)settings.Attribute("Hard") ?? true, Clearance = (bool?)settings.Attribute("Clearance") ?? true, Priorities = (string)settings.Attribute("Priorities") ?? "ABC" };
                var rows = MatrixEngine.Run(doc, matrix, project, options); string csv = RunHistory.Write(RunHistory.Folder(project, doc.FileName), rows);
                return new XElement("Run", new XAttribute("Tests", rows.Count), new XAttribute("Errors", rows.Count(r => r.Error.Length > 0)), new XAttribute("Csv", csv), rows.Select(r => new XElement("Test", new XAttribute("Name", r.Test), new XAttribute("Total", r.Total), new XAttribute("Error", r.Error))));
            }
            if (operation == "health")
            {
                string root = (string)settings.Attribute("SourceRoot"); var scan = string.IsNullOrEmpty(root) ? null : ModelScanner.Scan(root, project);
                var issues = MatrixEngine.Health(doc, matrix, project, scan);
                return new XElement("Health", new XAttribute("Issues", issues.Count), issues.Select(i => new XElement("Issue", new XAttribute("Severity", i.Severity), new XAttribute("Item", i.Item), i.Message)));
            }
            throw new ArgumentException("Unknown Clash Matrix operation: " + operation);
        }
    }
}
