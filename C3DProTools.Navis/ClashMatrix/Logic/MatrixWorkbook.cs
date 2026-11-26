using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace C3DProTools.Navis.ClashMatrix
{
    /// <summary>Small Open XML workbook adapter. No Excel installation or third-party DLL is needed in Navisworks.</summary>
    public static class MatrixWorkbook
    {
        public static MatrixDefinition Read(string path)
        {
            var sheets = WorkbookTables.Read(path);
            var m = new MatrixDefinition();
            foreach (var r in Rows(sheets, "Search Sets", "Key", "Folder", "Name", "Property", "Patterns", "Flexibility", "Description"))
                m.Sets.Add(new MatrixSet { Key = r[0], Folder = r[1], Name = r[2], Property = r[3], Patterns = r[4], Flexibility = r[5], Description = r[6] });
            foreach (var r in Rows(sheets, "Networks", "Set Key", "Number", "Name", "Family"))
                m.Networks.Add(new MatrixNetwork { SetKey = r[0], Number = r[1].PadLeft(2, '0'), Name = r[2], Family = r[3] });
            foreach (var r in Rows(sheets, "Targets", "Key", "Name", "Set Keys", "Flexibility", "Clearance mm", "Clearance Status"))
                m.Targets.Add(new MatrixTarget { Key = r[0], Name = r[1], SetKeys = r[2], Flexibility = r[3], ClearanceMm = Number(r[4], "Targets " + r[0]), ClearanceStatus = r[5] });
            foreach (var r in Rows(sheets, "Priority Rules", "Pair", "Priority", "Hard Tolerance mm"))
                m.Rules.Add(new MatrixRule { Pair = r[0], Priority = r[1], ToleranceMm = Number(r[2], "Priority Rules " + r[0]) ?? throw new InvalidDataException("Missing hard tolerance: " + r[0]) });
            var separation = Rows(sheets, "Separation", "Pair", "Clearance mm", "Status").ToList();
            if (separation.Count != 1 || separation[0][0] != "Power-Telecom") throw new InvalidDataException("Separation needs one Power-Telecom row.");
            m.PowerTelecomMm = Number(separation[0][1], "Power-Telecom") ?? throw new InvalidDataException("Missing power / telecom clearance.");
            m.PowerTelecomStatus = separation[0][2];
            foreach (var r in Rows(sheets, "Test Overrides", "Test ID", "Enabled", "Priority", "Value mm", "Note"))
            {
                if (r[1] != "TRUE" && r[1] != "FALSE" && r[1] != "1" && r[1] != "0") throw new InvalidDataException("Enabled must be TRUE or FALSE: " + r[0]);
                m.Overrides.Add(new MatrixOverride { TestId = r[0], Enabled = r[1] == "TRUE" || r[1] == "1", Priority = r[2], ValueMm = Number(r[3], "Override " + r[0]), Note = r[4] });
            }
            m.Generate(); return m;
        }
        static double? Number(string s, string where)
        {
            if (s.Length == 0) return null;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) throw new InvalidDataException("Invalid number at " + where + ": " + s);
            return v;
        }
        static IEnumerable<string[]> Rows(Dictionary<string, List<string[]>> sheets, string sheet, params string[] headers)
        {
            if (!sheets.TryGetValue(sheet, out var rows) || rows.Count == 0) throw new InvalidDataException("Missing input sheet '" + sheet + "'. Create an editable matrix with Clash Matrix first; the old generated workbook is a report.");
            if (!headers.SequenceEqual(rows[0].Take(headers.Length))) throw new InvalidDataException("Unexpected column headings on '" + sheet + "'. Expected: " + string.Join(", ", headers));
            return rows.Skip(1).Where(r => r.Any(s => s.Length > 0)).Select(r => Enumerable.Range(0, headers.Length).Select(i => i < r.Length ? r[i].Trim() : "").ToArray());
        }
        public static void Write(string path, MatrixDefinition m)
        {
            var tests = m.Generate();
            var tables = new List<WorkbookTable>
            {
                new WorkbookTable("Read Me", new[] { "Clash Matrix — KSIA Central dry utilities", "Instructions" }, new[] {
                    new[] { "Source", "Handoff and tested gen.py, 26 November 2026. Initial definition: 32 sets, 162 tests." },
                    new[] { "Edit", "Search Sets, Networks, Targets, Priority Rules, Separation and Test Overrides are the inputs. Save Excel, then Preview / Apply in Navisworks." },
                    new[] { "Stable keys", "Keep existing Key / Set Key / Test ID values when renaming a set, network or target. These identify existing tests and preserve their review history." },
                    new[] { "Units", "All tolerances and clearances in this workbook are millimetres. Navisworks converts them to the open document's units." },
                    new[] { "Clearances", "300 mm values are PROVISIONAL pending the approved KSIA separation rules. They are not a compliance certificate." },
                    new[] { "One test", "Copy its Test ID from Test List to Test Overrides. Enabled TRUE; optional Priority and Value mm replace the generated values. FALSE disables the definition; the old test is reported as an orphan and kept." },
                    new[] { "Reports", "Matrix and Test List are generated views. Export a fresh workbook after editing the inputs to refresh these views." },
                    new[] { "Updates", "Apply edits existing settings. It does not rerun tests, delete tests, clear results or save the NWF. Run the affected tests and save the NWF separately." },
                    new[] { "Pattern", "Includes separated by ; are OR. |! starts excluded layers separated by ;. Every include repeats all layer exclusions." }
                }, new[] { 24d, 115d }),
                new WorkbookTable("Matrix", new[] { "Network" }.Concat(m.Networks.Select(n => "DRY-" + n.Name)).Concat(m.Targets.Select(t => t.Name)),
                    m.Networks.Select(n => new[] { n.Label }.Concat(m.Networks.Select(other => n.SetKey == other.SetKey ? "—" : Cell(tests, n.Label, "DRY-" + other.Name))).Concat(m.Targets.Select(t => Cell(tests, n.Label, t.Name))).ToArray()), null),
                new WorkbookTable("Test List", new[] { "Test ID", "Network", "Navisworks Test Name", "Priority", "Type", "Value mm", "Side A keys", "Side B keys", "Note" },
                    tests.Select(t => new[] { t.Id, t.Network, t.Name, t.Priority, t.Clearance ? "Clearance" : "Hard", F(t.ValueMm), string.Join(";", t.SideA), string.Join(";", t.SideB), t.Note }), new[] { 40d, 20, 65, 10, 12, 12, 16, 28, 36 }),
                new WorkbookTable("Search Sets", new[] { "Key", "Folder", "Name", "Property", "Patterns", "Flexibility", "Description" }, m.Sets.Select(s => new[] { s.Key, s.Folder, s.Name, s.Property, s.Patterns, s.Flexibility, s.Description }), new[] { 12d, 46, 52, 12, 95, 12, 65 }),
                new WorkbookTable("Networks", new[] { "Set Key", "Number", "Name", "Family" }, m.Networks.Select(n => new[] { n.SetKey, n.Number, n.Name, n.Family }), new[] { 16d, 12, 24, 18 }),
                new WorkbookTable("Targets", new[] { "Key", "Name", "Set Keys", "Flexibility", "Clearance mm", "Clearance Status" }, m.Targets.Select(t => new[] { t.Key, t.Name, t.SetKeys, t.Flexibility, t.ClearanceMm.HasValue ? F(t.ClearanceMm.Value) : "", t.ClearanceStatus }), new[] { 12d, 45, 28, 14, 18, 22 }),
                new WorkbookTable("Priority Rules", new[] { "Pair", "Priority", "Hard Tolerance mm" }, m.Rules.Select(r => new[] { r.Pair, r.Priority, F(r.ToleranceMm) }), new[] { 16d, 16, 24 }),
                new WorkbookTable("Separation", new[] { "Pair", "Clearance mm", "Status" }, new[] { new[] { "Power-Telecom", F(m.PowerTelecomMm), m.PowerTelecomStatus } }, new[] { 24d, 20, 24 }),
                new WorkbookTable("Test Overrides", new[] { "Test ID", "Enabled", "Priority", "Value mm", "Note" }, m.Overrides.Select(o => new[] { o.TestId, o.Enabled ? "TRUE" : "FALSE", o.Priority, o.ValueMm.HasValue ? F(o.ValueMm.Value) : "", o.Note }), new[] { 45d, 14, 12, 16, 65 })
            };
            WorkbookTables.Write(path, tables);
        }
        static string Cell(List<MatrixTest> tests, string network, string partner) => string.Join(" + ", tests.Where(t => t.Network == network && t.Partner == partner).Select(t => t.Clearance ? "CLR " + F(t.ValueMm) : t.Priority));
        static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    }
    public sealed class WorkbookTable
    {
        public string Name;
        public string[] Headers;
        public IEnumerable<string[]> Rows;
        public double[] Widths;
        public WorkbookTable(string name, IEnumerable<string> headers, IEnumerable<string[]> rows, double[] widths) { Name = name; Headers = headers.ToArray(); Rows = rows; Widths = widths; }
    }
    public static class WorkbookTables
    {
        static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
        static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";
        static readonly HashSet<string> NumericHeaders = new HashSet<string>(new[] { "Value mm", "Clearance mm", "Hard Tolerance mm", "Tests", "Errors", "Present clashes", "Total", "New", "Active", "Reviewed", "Approved", "Resolved", "Seconds", "Tolerance mm", "New since previous", "Resolved since previous" }, StringComparer.Ordinal);
        public static void Write(string path, IEnumerable<WorkbookTable> source)
        {
            var tables = source.ToList();
            string full = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(full));
            string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    Part(zip, "[Content_Types].xml", new XElement(C + "Types",
                        new XElement(C + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                        new XElement(C + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                        Override("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"), Override("/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),
                        tables.Select((t, i) => Override("/xl/worksheets/sheet" + (i + 1) + ".xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));
                    Part(zip, "_rels/.rels", new XElement(P + "Relationships", Relationship("rId1", "officeDocument", "xl/workbook.xml")));
                    Part(zip, "xl/workbook.xml", new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R), new XElement(S + "sheets", tables.Select((t, i) => new XElement(S + "sheet", new XAttribute("name", t.Name), new XAttribute("sheetId", i + 1), new XAttribute(R + "id", "rId" + (i + 1)))))));
                    Part(zip, "xl/_rels/workbook.xml.rels", new XElement(P + "Relationships", tables.Select((t, i) => Relationship("rId" + (i + 1), "worksheet", "worksheets/sheet" + (i + 1) + ".xml")), Relationship("rIdStyles", "styles", "styles.xml")));
                    Part(zip, "xl/styles.xml", Styles());
                    for (int i = 0; i < tables.Count; i++) Part(zip, "xl/worksheets/sheet" + (i + 1) + ".xml", Sheet(tables[i]));
                }
                if (File.Exists(full)) File.Replace(temp, full, full + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                else File.Move(temp, full);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        static XElement Override(string part, string type) => new XElement(C + "Override", new XAttribute("PartName", part), new XAttribute("ContentType", type));
        static XElement Relationship(string id, string type, string target) => new XElement(P + "Relationship", new XAttribute("Id", id), new XAttribute("Type", R + type), new XAttribute("Target", target));
        static void Part(ZipArchive zip, string name, XElement xml) { using (var stream = zip.CreateEntry(name).Open()) new XDocument(new XDeclaration("1.0", "utf-8", "yes"), xml).Save(stream); }
        static XElement Styles() => XElement.Parse("<styleSheet xmlns='" + S + "'><fonts count='3'><font><sz val='11'/><name val='Calibri'/></font><font><b/><sz val='11'/><color rgb='FFFFFFFF'/><name val='Calibri'/></font><font><sz val='11'/><color rgb='FF1F4E78'/><name val='Calibri'/></font></fonts><fills count='5'><fill><patternFill patternType='none'/></fill><fill><patternFill patternType='gray125'/></fill><fill><patternFill patternType='solid'><fgColor rgb='FF263F50'/><bgColor indexed='64'/></patternFill></fill><fill><patternFill patternType='solid'><fgColor rgb='FFFFE5B4'/><bgColor indexed='64'/></patternFill></fill><fill><patternFill patternType='solid'><fgColor rgb='FFEBF1F5'/><bgColor indexed='64'/></patternFill></fill></fills><borders count='1'><border/></borders><cellStyleXfs count='1'><xf numFmtId='0' fontId='0' fillId='0' borderId='0'/></cellStyleXfs><cellXfs count='5'><xf numFmtId='0' fontId='0' fillId='0' borderId='0' xfId='0'><alignment vertical='top' wrapText='1'/></xf><xf numFmtId='0' fontId='1' fillId='2' borderId='0' xfId='0' applyFill='1' applyFont='1'><alignment vertical='center' wrapText='1'/></xf><xf numFmtId='0' fontId='2' fillId='0' borderId='0' xfId='0' applyFont='1'><alignment vertical='top' wrapText='1'/></xf><xf numFmtId='0' fontId='0' fillId='3' borderId='0' xfId='0' applyFill='1'><alignment vertical='top' wrapText='1'/></xf><xf numFmtId='0' fontId='0' fillId='4' borderId='0' xfId='0' applyFill='1'><alignment vertical='top' wrapText='1'/></xf></cellXfs><cellStyles count='1'><cellStyle name='Normal' xfId='0' builtinId='0'/></cellStyles></styleSheet>");
        static XElement Sheet(WorkbookTable table)
        {
            var rows = new[] { table.Headers }.Concat(table.Rows).ToList();
            bool input = new[] { "Search Sets", "Networks", "Targets", "Priority Rules", "Separation", "Test Overrides" }.Contains(table.Name);
            return new XElement(S + "worksheet",
                new XElement(S + "dimension", new XAttribute("ref", "A1:" + Column(table.Headers.Length) + rows.Count)),
                new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("workbookViewId", 0), new XElement(S + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
                new XElement(S + "sheetFormatPr", new XAttribute("defaultRowHeight", 30)),
                new XElement(S + "cols", Enumerable.Range(0, table.Headers.Length).Select(i => new XElement(S + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", table.Widths != null && i < table.Widths.Length ? table.Widths[i] : i == 0 ? 25 : 20), new XAttribute("customWidth", 1)))),
                new XElement(S + "sheetData", rows.Select((r, i) => new XElement(S + "row", new XAttribute("r", i + 1), i == 0 ? new XAttribute("ht", 42) : null, i == 0 ? new XAttribute("customHeight", 1) : null,
                    r.Select((v, j) => Cell(table, i, j, v, i == 0 ? 1 : (v ?? "").IndexOf("Provisional", StringComparison.OrdinalIgnoreCase) >= 0 ? 3 : input ? 2 : i % 2 == 0 ? 4 : 0))))),
                table.Name == "Read Me" || table.Name == "Matrix" ? null : new XElement(S + "autoFilter", new XAttribute("ref", "A1:" + Column(table.Headers.Length) + rows.Count)),
                new XElement(S + "pageMargins", new XAttribute("left", .25), new XAttribute("right", .25), new XAttribute("top", .5), new XAttribute("bottom", .5), new XAttribute("header", .2), new XAttribute("footer", .2)),
                new XElement(S + "pageSetup", new XAttribute("orientation", "landscape"), new XAttribute("paperSize", 8), new XAttribute("fitToWidth", 1), new XAttribute("fitToHeight", 0)));
        }
        static XElement Cell(WorkbookTable table, int row, int column, string value, int style)
        {
            var cell = new XElement(S + "c", new XAttribute("r", Column(column + 1) + (row + 1)), new XAttribute("s", style));
            if (row > 0 && NumericHeaders.Contains(table.Headers[column]) && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) cell.Add(new XElement(S + "v", number.ToString("R", CultureInfo.InvariantCulture)));
            else cell.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is", new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value ?? "")));
            return cell;
        }
        public static Dictionary<string, List<string[]>> Read(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                XDocument Load(string p) { var entry = zip.GetEntry(p) ?? throw new InvalidDataException("Missing workbook part: " + p); using (var s = entry.Open()) return XDocument.Load(s); }
                var strings = zip.GetEntry("xl/sharedStrings.xml") == null ? new List<string>() : Load("xl/sharedStrings.xml").Descendants(S + "si").Select(x => string.Concat(x.Descendants(S + "t").Where(t => !t.Ancestors(S + "rPh").Any()).Select(t => t.Value))).ToList();
                var rels = Load("xl/_rels/workbook.xml.rels").Descendants(P + "Relationship").ToDictionary(x => (string)x.Attribute("Id"), x => (string)x.Attribute("Target"));
                var result = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
                foreach (var sheet in Load("xl/workbook.xml").Descendants(S + "sheet"))
                {
                    string name = (string)sheet.Attribute("name"), target = rels[(string)sheet.Attribute(R + "id")];
                    string part = target.StartsWith("/") ? target.TrimStart('/') : new Uri(new Uri("http://workbook/xl/"), target).AbsolutePath.TrimStart('/');
                    var rows = new List<string[]>();
                    foreach (var row in Load(part).Descendants(S + "row"))
                    {
                        var cells = new List<string>();
                        foreach (var c in row.Elements(S + "c"))
                        {
                            if (c.Element(S + "f") != null && new[] { "Search Sets", "Networks", "Targets", "Priority Rules", "Separation", "Test Overrides" }.Contains(name)) throw new InvalidDataException("Use explicit values in input cells, not cached formulas: " + name + "!" + c.Attribute("r"));
                            int at = Index((string)c.Attribute("r")); while (cells.Count <= at) cells.Add("");
                            string type = (string)c.Attribute("t"), v = (string)c.Element(S + "v") ?? "";
                            cells[at] = type == "s" ? strings[int.Parse(v, CultureInfo.InvariantCulture)] : type == "inlineStr" ? string.Concat(c.Descendants(S + "t").Select(t => t.Value)) : type == "b" ? v == "1" ? "TRUE" : "FALSE" : v;
                        }
                        rows.Add(cells.ToArray());
                    }
                    result.Add(name, rows);
                }
                return result;
            }
        }
        static string Column(int n) { string s = ""; while (n > 0) { n--; s = (char)('A' + n % 26) + s; n /= 26; } return s; }
        static int Index(string cell) { int n = 0; foreach (char c in cell) { if (!char.IsLetter(c)) break; n = n * 26 + char.ToUpperInvariant(c) - 'A' + 1; } return n - 1; }
    }
}
