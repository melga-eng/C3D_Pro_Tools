using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;

namespace C3DProTools.Features.PropertySets
{
    /// <summary>
    /// Reads the cell text of an .xlsx workbook (the project BOQ, the programme export, the Uniclass tables) with no Excel and
    /// no extra library: an .xlsx is a zip of XML parts. Values only; formulas give their cached result.
    /// </summary>
    internal static class XlsxReader
    {
        /// <summary>Every sheet as rows of cell text, in workbook order; a missing cell is "".</summary>
        public static List<(string sheet, List<string[]> rows)> Read(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                return Read(zip);
        }

        internal static List<(string sheet, List<string[]> rows)> Read(ZipArchive zip)
        {
            List<string> shared = SharedStrings(zip);
            Dictionary<string, string> rels = Relations(zip, "xl/_rels/workbook.xml.rels");
            var result = new List<(string, List<string[]>)>();
            ZipArchiveEntry wb = zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException("Not an Excel workbook (no xl/workbook.xml).");
            using (XmlReader r = XmlReader.Create(wb.Open()))
            {
                while (r.Read())
                {
                    if (r.NodeType != XmlNodeType.Element || r.LocalName != "sheet") continue;
                    string name = r.GetAttribute("name");
                    string rid = r.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                    if (rid == null || !rels.TryGetValue(rid, out string target)) continue;
                    string part = target.StartsWith("/") ? target.Substring(1) : "xl/" + target;
                    ZipArchiveEntry e = zip.GetEntry(part);
                    if (e != null) result.Add((name, Sheet(e, shared)));
                }
            }
            return result;
        }

        private static Dictionary<string, string> Relations(ZipArchive zip, string part)
        {
            var d = new Dictionary<string, string>();
            ZipArchiveEntry e = zip.GetEntry(part);
            if (e == null) return d;
            using (XmlReader r = XmlReader.Create(e.Open()))
                while (r.Read())
                    if (r.NodeType == XmlNodeType.Element && r.LocalName == "Relationship")
                        d[r.GetAttribute("Id")] = r.GetAttribute("Target");
            return d;
        }

        private static List<string> SharedStrings(ZipArchive zip)
        {
            var list = new List<string>();
            ZipArchiveEntry e = zip.GetEntry("xl/sharedStrings.xml");
            if (e == null) return list;
            using (XmlReader r = XmlReader.Create(e.Open()))
            {
                System.Text.StringBuilder cur = null;
                bool phonetic = false;   // <rPh> runs (phonetic guides) also hold <t>; their text is not part of the cell
                bool moved = false;      // ReadElementContentAsString already stands on the next node: do not skip it
                while (moved || r.Read())
                {
                    moved = false;
                    if (r.NodeType == XmlNodeType.Element && r.LocalName == "si") { cur = new System.Text.StringBuilder(); phonetic = false; }
                    else if (r.NodeType == XmlNodeType.Element && r.LocalName == "rPh" && !r.IsEmptyElement) phonetic = true;
                    else if (r.NodeType == XmlNodeType.EndElement && r.LocalName == "rPh") phonetic = false;
                    else if (r.NodeType == XmlNodeType.Element && r.LocalName == "t" && cur != null && !r.IsEmptyElement && !phonetic)
                    { cur.Append(r.ReadElementContentAsString()); moved = true; }
                    else if (r.NodeType == XmlNodeType.EndElement && r.LocalName == "si" && cur != null) { list.Add(cur.ToString()); cur = null; }
                }
            }
            return list;
        }

        private static List<string[]> Sheet(ZipArchiveEntry e, List<string> shared)
        {
            var rows = new List<string[]>();
            using (XmlReader r = XmlReader.Create(e.Open()))
            {
                List<string> row = null;
                string type = null, cellRef = null; bool inValue = false; string value = null;
                bool moved = false;   // see SharedStrings
                while (moved || r.Read())
                {
                    moved = false;
                    if (r.NodeType == XmlNodeType.Element)
                    {
                        switch (r.LocalName)
                        {
                            case "row":
                                row = new List<string>();
                                if (r.IsEmptyElement) { rows.Add(row.ToArray()); row = null; }
                                break;
                            case "c":
                                type = r.GetAttribute("t"); cellRef = r.GetAttribute("r"); value = null;
                                if (r.IsEmptyElement) Put(row, cellRef, "");
                                break;
                            case "v": inValue = true; break;
                            case "t": if (type == "inlineStr" && !r.IsEmptyElement) { value = (value ?? "") + r.ReadElementContentAsString(); moved = true; } break;
                        }
                    }
                    else if (r.NodeType == XmlNodeType.Text && inValue) value = r.Value;
                    else if (r.NodeType == XmlNodeType.EndElement)
                    {
                        if (r.LocalName == "v") inValue = false;
                        else if (r.LocalName == "c" && row != null)
                        {
                            string text = value ?? "";
                            if (type == "s" && int.TryParse(text, out int i) && i >= 0 && i < shared.Count) text = shared[i];
                            else if (type == "b") text = text == "1" ? "TRUE" : "FALSE";
                            Put(row, cellRef, text);
                        }
                        else if (r.LocalName == "row" && row != null) { rows.Add(row.ToArray()); row = null; }
                    }
                }
            }
            return rows;
        }

        private static void Put(List<string> row, string cellRef, string text)
        {
            if (row == null) return;
            int col = Column(cellRef);
            if (col < 0) col = row.Count;
            while (row.Count < col) row.Add("");
            if (row.Count == col) row.Add(text); else row[col] = text;
        }

        /// <summary>"C12" -> 2 (zero-based); -1 when there is no reference.</summary>
        internal static int Column(string cellRef)
        {
            if (string.IsNullOrEmpty(cellRef)) return -1;
            int n = 0, i = 0;
            for (; i < cellRef.Length && char.IsLetter(cellRef[i]); i++) n = n * 26 + (char.ToUpperInvariant(cellRef[i]) - 'A' + 1);
            return i == 0 ? -1 : n - 1;
        }
    }
}
