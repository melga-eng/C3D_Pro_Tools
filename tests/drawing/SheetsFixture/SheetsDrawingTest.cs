using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.SheetsDrawingTest))]

namespace C3DProTools.DrawingTests;

/// <summary>
/// Test only, on a copy of the user's AGL 048499 drawing (whose match lines and parts the user set right by hand).
/// SCRAMBLE records every sheet's match lines and sheet ID text, then clears all match lines and gives one sheet a wrong
/// tile-part ("SHEET-139-A" on the 140-A sheet). The script runs C3DPROSHEETS Fix; VERIFY checks that every match line is
/// back as the user had it and the sheet is 140-A again (its part from what its viewport shows).
/// </summary>
public sealed class SheetsDrawingTest
{
    private static readonly string[] Tags = { "MATCHLINERIGHT", "MATCHLINELEFT", "MATCHLINEUP", "MATCHLINEDOWN" };
    private static readonly Regex SheetId = new Regex(@"^SHEET-\d+-[A-Z]$");
    private static readonly Dictionary<string, string> Before = new();
    private static string _moved = "";

    private static Document Doc => AcApp.DocumentManager.MdiActiveDocument;
    private static void Log(string t) => Doc.Editor.WriteMessage("\n" + t);

    /// <summary>Every paper space layout with its title block attributes and its sheet ID text.</summary>
    private static IEnumerable<(string layout, List<AttributeReference> atts, Entity idText)> Sheets(Transaction tr, OpenMode mode)
    {
        var layouts = (DBDictionary)tr.GetObject(Doc.Database.LayoutDictionaryId, OpenMode.ForRead);
        foreach (DBDictionaryEntry de in layouts)
        {
            var lay = (Layout)tr.GetObject(de.Value, OpenMode.ForRead);
            if (lay.ModelType) continue;
            var btr = (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead);
            var atts = new List<AttributeReference>();
            Entity idText = null;
            foreach (ObjectId id in btr)
            {
                Entity e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e is BlockReference br)
                    foreach (ObjectId a in br.AttributeCollection)
                        if (tr.GetObject(a, mode) is AttributeReference ar && Tags.Contains(ar.Tag.ToUpperInvariant())) atts.Add(ar);
                if ((e is MText m && SheetId.IsMatch(m.Text.Trim())) || (e is DBText t && SheetId.IsMatch(t.TextString.Trim())))
                    idText = mode == OpenMode.ForWrite ? (Entity)tr.GetObject(id, OpenMode.ForWrite) : e;
            }
            if (atts.Count > 0) yield return (lay.LayoutName, atts, idText);
        }
    }

    private static string IdOf(Entity e) => e is MText m ? m.Text.Trim() : ((DBText)e).TextString.Trim();

    [CommandMethod("C3DPROSHEETSSCRAMBLE", CommandFlags.Modal)]
    public void Scramble()
    {
        try
        {
            using DocumentLock l = Doc.LockDocument();
            using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
            Before.Clear();
            // Links you made between views that do not meet (a route jump, 145-D to 146-B 320 m apart, or a diagonal) cannot
            // come from the views: they are kept, and Fix must leave them as they are.
            var jumps = new HashSet<string>();
            {
                var rx = new Regex(@"SEE DRAWING (?<n>\S+)");
                List<C3DProTools.SheetRecord> recs = C3DProTools.SheetManager.Read(tr, Doc.Database, new C3DProTools.SheetProfile());
                foreach (var r in recs.Where(x => x.ViewOutline != null))
                    foreach (string tag in Tags)
                        // Kept: a link to a sheet whose view does not meet this one's on any side (a route jump, or a diagonal).
                        if (rx.Match(r.Attr(tag)) is Match m && m.Success && recs.FirstOrDefault(x => x.Layout == m.Groups["n"].Value) is C3DProTools.SheetRecord n
                            && !(C3DProTools.SheetManager.NeighbourSides(recs, r, new C3DProTools.SheetProfile())?.Values.Any(v => v.Contains(n)) ?? false))
                            jumps.Add(r.Layout + "|" + tag);
            }
            var all = Sheets(tr, OpenMode.ForWrite).ToList();
            // XXXXX2 (139-B) lies below XXXXX1 (120-D): naming it on the right is the wrong side, and Fix must clear it.
            string far = all.Select(x => x.layout).FirstOrDefault(n => n.EndsWith("XXXXX2")) ?? "";
            foreach (var (layout, atts, idText) in all)
            {
                foreach (AttributeReference a in atts)
                {
                    Before[layout + "|" + a.Tag] = a.TextString;
                    if (jumps.Contains(layout + "|" + a.Tag.ToUpperInvariant())) continue;
                    // A wrong-side reference on the first sheet.
                    a.TextString = layout.EndsWith("XXXXX1") && a.Tag.Equals("MATCHLINERIGHT", StringComparison.OrdinalIgnoreCase) && far.Length > 0
                        ? "FOR CONTINUATION SEE DRAWING " + far : "";
                }
                if (idText != null)
                {
                    Before[layout + "|ID"] = IdOf(idText);
                    if (IdOf(idText) == "SHEET-140-A")
                    {
                        _moved = layout;
                        if (idText is MText m) m.Contents = "SHEET-139-A"; else ((DBText)idText).TextString = "SHEET-139-A";
                    }
                }
            }
            tr.Commit();
            Log($"SHEETS-JUMPS kept {jumps.Count}: {string.Join(", ", jumps)}");
            Log($"SHEETS-SCRAMBLED {Before.Count(k => !k.Key.EndsWith("|ID"))} match lines cleared, {Before.Values.Count(v => v.Length > 0 && v.StartsWith("FOR"))} had a value; {_moved} now says SHEET-139-A");
        }
        catch (Exception ex) { Log("SHEETS-FAIL (scramble): " + ex.Message); }
    }

    /// <summary>For each match line you set, how far apart the two sheets' views are in model space (0 = they meet).</summary>
    [CommandMethod("C3DPROSHEETSGAPS", CommandFlags.Modal)]
    public void Gaps()
    {
        using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
        var p = new C3DProTools.SheetProfile();
        List<C3DProTools.SheetRecord> sheets = C3DProTools.SheetManager.Read(tr, Doc.Database, p);
        var rx = new Regex(@"SEE DRAWING (?<n>\S+)");
        foreach (var s in sheets.Where(x => x.ViewOutline != null))
            foreach (string tag in Tags)
                if (rx.Match(s.Attr(tag)) is Match m && m.Success && sheets.FirstOrDefault(x => x.Layout == m.Groups["n"].Value) is C3DProTools.SheetRecord n && n.ViewOutline != null)
                {
                    double gap = s.ViewOutline.Min(a => Seg(n.ViewOutline, a));
                    gap = Math.Min(gap, n.ViewOutline.Min(b => Seg(s.ViewOutline, b)));
                    Log($"SHEETS-GAP {s.TilePart} {tag} -> {n.TilePart}: {gap:0.00} m");
                }
        tr.Commit();
    }

    private static double Seg(IReadOnlyList<C3DProTools.Features.Sheets.Application.Pt> poly, C3DProTools.Features.Sheets.Application.Pt p)
    {
        double best = double.MaxValue;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            double dx = b.X - a.X, dy = b.Y - a.Y, t = Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy)));
            best = Math.Min(best, Math.Sqrt(Math.Pow(a.X + t * dx - p.X, 2) + Math.Pow(a.Y + t * dy - p.Y, 2)));
        }
        return best;
    }

    [CommandMethod("C3DPROSHEETSVERIFY", CommandFlags.Modal)]
    public void Verify()
    {
        try
        {
            using Transaction tr = Doc.Database.TransactionManager.StartTransaction();
            int same = 0, wrong = 0;
            foreach (var (layout, atts, idText) in Sheets(tr, OpenMode.ForRead))
            {
                foreach (AttributeReference a in atts)
                {
                    string was = Before.TryGetValue(layout + "|" + a.Tag, out string v) ? v : "";
                    if (a.TextString == was) same++;
                    else { wrong++; Log($"SHEETS-DIFF {layout} {a.Tag}: \"{a.TextString}\" (you had \"{was}\")"); }
                }
                if (idText != null && Before.TryGetValue(layout + "|ID", out string id) && IdOf(idText) != id)
                { wrong++; Log($"SHEETS-DIFF {layout} sheet ID {IdOf(idText)} (you had {id})"); }
            }
            tr.Commit();
            Log(wrong == 0 ? $"SHEETS-PASS {same} match lines as you had them, {_moved} is 140-A again" : $"SHEETS-FAIL {wrong} differ");
        }
        catch (Exception ex) { Log("SHEETS-FAIL (verify): " + ex.Message); }
    }
}
