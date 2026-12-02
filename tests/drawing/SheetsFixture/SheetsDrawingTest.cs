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
            foreach (var (layout, atts, idText) in Sheets(tr, OpenMode.ForWrite).ToList())
            {
                foreach (AttributeReference a in atts) { Before[layout + "|" + a.Tag] = a.TextString; a.TextString = ""; }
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
            Log($"SHEETS-SCRAMBLED {Before.Count(k => !k.Key.EndsWith("|ID"))} match lines cleared, {Before.Values.Count(v => v.Length > 0 && v.StartsWith("FOR"))} had a value; {_moved} now says SHEET-139-A");
        }
        catch (Exception ex) { Log("SHEETS-FAIL (scramble): " + ex.Message); }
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
