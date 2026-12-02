using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;
using C3DProTools;
using C3DProTools.Features.Standards;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.StyleNamesDrawingTest))]

namespace C3DProTools.DrawingTests
{
    /// <summary>
    /// Test only. Prepare seeds clash cases on the drawing copy (pipe styles and a text style carrying JCB_ / FCC_), the real
    /// C3DPROSTYLENAMES runs between, Verify checks the names, which style was kept, and that every user moved to it.
    /// </summary>
    public sealed class StyleNamesDrawingTest
    {
        private static readonly Dictionary<string, ObjectId> Seeded = new Dictionary<string, ObjectId>();
        private static readonly List<ObjectId> Pipes = new List<ObjectId>();
        private static ObjectId _text, _dim;

        private static void Say(string s) => AcadApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n" + s);

        [CommandMethod("C3DPROSTYLENAMESPREPARE")]
        public void Prepare()
        {
            Database db = AcadApp.DocumentManager.MdiActiveDocument.Database;
            CivilDocument civil = CivilDocument.GetCivilDocument(db);
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    BlockTableRecord model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                    foreach (ObjectId id in model)
                        if (id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Pipe)))) Pipes.Add(id);
                    if (Pipes.Count < 8) throw new InvalidOperationException($"needs 8 pipes, the drawing has {Pipes.Count}");
                    ObjectId baseId = Pipes.Select(p => ((Pipe)tr.GetObject(p, OpenMode.ForRead)).StyleId)
                        .GroupBy(s => s).OrderByDescending(g => g.Count()).First().Key;
                    PipeStyle based = (PipeStyle)tr.GetObject(baseId, OpenMode.ForRead);

                    foreach (string name in new[] { "JCB_NAMETEST", "FCC_NAMETEST", "JCB_NAMEDIFF", "FCC_NAMEDIFF",
                                 "JCB_NAMEUNUSED", "FCC_NAMEUNUSED", "KSIA_NAMEKEEP", "JCB_NAMEKEEP" })
                        Seeded[name] = based.CopyAsSibling(name);

                    // A copy that looks different: another colour and linetype scale for the outside walls.
                    PipeStyle diff = (PipeStyle)tr.GetObject(Seeded["JCB_NAMEDIFF"], OpenMode.ForWrite);
                    DisplayStyle walls = diff.GetDisplayStylePlan(PipeDisplayStylePlanType.OutsideWalls);
                    walls.Color = Color.FromColorIndex(ColorMethod.ByAci, 1);
                    walls.LinetypeScale = 7;

                    void Use(int from, int to, string style)
                    {
                        for (int i = from; i <= to; i++) ((Pipe)tr.GetObject(Pipes[i], OpenMode.ForWrite)).StyleId = Seeded[style];
                    }
                    Use(0, 4, "JCB_NAMETEST");   // 5 pipes: kept
                    Use(5, 6, "FCC_NAMETEST");   // 2 pipes: merged into it (same look)
                    Use(7, 7, "FCC_NAMEDIFF");   // 1 pipe: kept; the unused, different JCB_NAMEDIFF merges into it

                    TextStyleTable texts = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
                    foreach (string name in new[] { "JCB_NAMETXT", "FCC_NAMETXT" })
                    {
                        TextStyleTableRecord t = new TextStyleTableRecord { Name = name, FileName = "arial.ttf", TextSize = 0 };
                        Seeded[name] = texts.Add(t);
                        tr.AddNewlyCreatedDBObject(t, true);
                    }
                    DBText text = new DBText { TextString = "Style names test", Height = 1, TextStyleId = Seeded["JCB_NAMETXT"] };
                    _text = model.AppendEntity(text);
                    tr.AddNewlyCreatedDBObject(text, true);

                    // Dimension styles that differ only in their linear family member ($0): text height 5 against 9.
                    DimStyleTable dims = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForWrite);
                    foreach (var (name, height) in new[] { ("JCB_NAMEDIM", 2.5), ("JCB_NAMEDIM$0", 5.0), ("FCC_NAMEDIM", 2.5), ("FCC_NAMEDIM$0", 9.0) })
                    {
                        DimStyleTableRecord d = new DimStyleTableRecord { Name = name, Dimtxt = height };
                        Seeded[name] = dims.Add(d);
                        tr.AddNewlyCreatedDBObject(d, true);
                    }
                    AlignedDimension dim = new AlignedDimension(new Autodesk.AutoCAD.Geometry.Point3d(0, 0, 0), new Autodesk.AutoCAD.Geometry.Point3d(10, 0, 0),
                        new Autodesk.AutoCAD.Geometry.Point3d(5, 3, 0), "", Seeded["JCB_NAMEDIM"]);
                    _dim = model.AppendEntity(dim);
                    tr.AddNewlyCreatedDBObject(dim, true);
                    tr.Commit();
                }

                // The look comparison itself: copies of one style look the same, the changed copy does not.
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    string Look(string n) => StyleLook.Of(tr, tr.GetObject(Seeded[n], OpenMode.ForRead));
                    string a = Look("JCB_NAMETEST"), b = Look("FCC_NAMETEST"), c = Look("JCB_NAMEDIFF"), d = Look("JCB_NAMETXT"), e = Look("FCC_NAMETXT");
                    if (a == null || b == null || c == null) Say("STYLE-NAMES-FAIL look could not be read");
                    else if (a != b)
                    {
                        List<string> ta = StyleLook.Tokens(tr, tr.GetObject(Seeded["JCB_NAMETEST"], OpenMode.ForRead));
                        List<string> tb = StyleLook.Tokens(tr, tr.GetObject(Seeded["FCC_NAMETEST"], OpenMode.ForRead));
                        List<string> diffs = Enumerable.Range(0, Math.Min(ta.Count, tb.Count)).Where(i => ta[i] != tb[i])
                            .Select(i => $"{i}: {ta[i]} / {tb[i]} (before: {string.Join(" ", ta.Skip(Math.Max(0, i - 3)).Take(Math.Min(3, i)))})").ToList();
                        Say($"STYLE-NAMES-FAIL copies look different, {ta.Count}/{tb.Count} tokens, {diffs.Count} differ: " + string.Join(" || ", diffs.Take(12)));
                    }
                    else if (a == c) Say("STYLE-NAMES-FAIL the changed copy looks the same");
                    else if (d == null || d != e) Say("STYLE-NAMES-FAIL text style copies look different");
                    else if (Look("JCB_NAMEDIM") == Look("FCC_NAMEDIM")) Say("STYLE-NAMES-FAIL dimension styles differing in $0 look the same");
                    else Say("STYLE-NAMES-LOOK ok (copies same, changed copy different)");
                    tr.Commit();
                }
                Say($"STYLE-NAMES-PREPARED {Seeded.Count} styles, {Pipes.Count} pipes");
            }
            catch (System.Exception ex) { Say("STYLE-NAMES-FAIL prepare: " + ex.Message); }
        }

        /// <summary>Diagnostic: the values where two styles' looks differ ("nameA|nameB", same collection).</summary>
        [CommandMethod("C3DPROSTYLENAMESDIFF")]
        public void Diff()
        {
            Autodesk.AutoCAD.EditorInput.Editor ed = AcadApp.DocumentManager.MdiActiveDocument.Editor;
            var pr = ed.GetString(new Autodesk.AutoCAD.EditorInput.PromptStringOptions("\nTwo style names A|B: ") { AllowSpaces = true });
            if (pr.Status != Autodesk.AutoCAD.EditorInput.PromptStatus.OK) return;
            string[] names = pr.StringResult.Split('|');
            Database db = AcadApp.DocumentManager.MdiActiveDocument.Database;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                List<StyleItem> items = StyleCatalog.Build(db, tr);
                foreach (StyleItem a in items.Where(i => i.Name == names[0]))
                    foreach (StyleItem b in items.Where(i => i.Name == names[1] && i.CollectionKey == a.CollectionKey))
                    {
                        List<string> ta = StyleLook.Tokens(tr, tr.GetObject(a.Id, OpenMode.ForRead));
                        List<string> tb = StyleLook.Tokens(tr, tr.GetObject(b.Id, OpenMode.ForRead));
                        if (ta == null || tb == null) { Say($"STYLE-NAMES-DIFF {a.FullCategory}: not readable"); continue; }
                        List<string> diffs = Enumerable.Range(0, Math.Min(ta.Count, tb.Count)).Where(i => ta[i] != tb[i])
                            .Select(i => $"{i}: {ta[i]} / {tb[i]} (before: {string.Join(" ", ta.Skip(Math.Max(0, i - 4)).Take(Math.Min(4, i)))})").ToList();
                        Say($"STYLE-NAMES-DIFF {a.FullCategory} | {a.Name} vs {b.Name} | {ta.Count}/{tb.Count} values | {diffs.Count} differ: " + string.Join(" || ", diffs.Take(15)));
                    }
                tr.Commit();
            }
        }

        [CommandMethod("C3DPROSTYLENAMESVERIFY")]
        public void Verify()
        {
            Database db = AcadApp.DocumentManager.MdiActiveDocument.Database;
            CivilDocument civil = CivilDocument.GetCivilDocument(db);
            List<string> fail = new List<string>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, ObjectId> pipeStyles = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId id in civil.Styles.PipeStyles) pipeStyles[((StyleBase)tr.GetObject(id, OpenMode.ForRead)).Name] = id;
                TextStyleTable texts = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);

                void Kept(string newName, string from)
                {
                    if (!pipeStyles.TryGetValue(newName, out ObjectId id)) fail.Add($"{newName} missing");
                    else if (id != Seeded[from]) fail.Add($"{newName} is not the kept {from}");
                }
                void Gone(string seeded)
                {
                    if (!Seeded[seeded].IsErased) fail.Add($"{seeded} still in the drawing");
                }
                Kept("KSIA_NAMETEST", "JCB_NAMETEST"); Gone("FCC_NAMETEST");
                Kept("KSIA_NAMEDIFF", "FCC_NAMEDIFF"); Gone("JCB_NAMEDIFF");
                Kept("KSIA_NAMEKEEP", "KSIA_NAMEKEEP"); Gone("JCB_NAMEKEEP");
                int unused = new[] { "JCB_NAMEUNUSED", "FCC_NAMEUNUSED" }.Count(n => !Seeded[n].IsErased);
                if (unused != 1 || !pipeStyles.ContainsKey("KSIA_NAMEUNUSED")) fail.Add($"unused pair: {unused} left, KSIA_NAMEUNUSED {(pipeStyles.ContainsKey("KSIA_NAMEUNUSED") ? "present" : "missing")}");
                if (pipeStyles.Keys.Any(n => n.StartsWith("JCB_NAME", StringComparison.OrdinalIgnoreCase) || n.StartsWith("FCC_NAME", StringComparison.OrdinalIgnoreCase)))
                    fail.Add("a JCB_/FCC_ test pipe style is left");

                for (int i = 0; i < 8; i++)
                {
                    ObjectId s = ((Pipe)tr.GetObject(Pipes[i], OpenMode.ForRead)).StyleId;
                    ObjectId want = i < 7 ? Seeded["JCB_NAMETEST"] : Seeded["FCC_NAMEDIFF"];
                    if (s != want) fail.Add($"pipe {i} has style {(s.IsNull || s.IsErased ? "none" : ((StyleBase)tr.GetObject(s, OpenMode.ForRead)).Name)}");
                }
                foreach (ObjectId id in Pipes)
                {
                    ObjectId s = ((Pipe)tr.GetObject(id, OpenMode.ForRead)).StyleId;
                    if (s.IsNull || s.IsErased) fail.Add($"pipe {id.Handle} has no style");
                }

                if (!texts.Has("KSIA_NAMETXT") || texts["KSIA_NAMETXT"] != Seeded["JCB_NAMETXT"]) fail.Add("KSIA_NAMETXT is not the kept JCB_NAMETXT");
                if (!Seeded["FCC_NAMETXT"].IsErased) fail.Add("FCC_NAMETXT still in the drawing");
                if (((DBText)tr.GetObject(_text, OpenMode.ForRead)).TextStyleId != Seeded["JCB_NAMETXT"]) fail.Add("the text left its style");

                DimStyleTable dims = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                if (!dims.Has("KSIA_NAMEDIM") || dims["KSIA_NAMEDIM"] != Seeded["JCB_NAMEDIM"]) fail.Add("KSIA_NAMEDIM is not the kept JCB_NAMEDIM");
                if (!dims.Has("KSIA_NAMEDIM$0") || dims["KSIA_NAMEDIM$0"] != Seeded["JCB_NAMEDIM$0"]) fail.Add("the $0 member was not renamed with its style");
                if (!Seeded["FCC_NAMEDIM"].IsErased) fail.Add("FCC_NAMEDIM still in the drawing");
                if (!Seeded["FCC_NAMEDIM$0"].IsErased) fail.Add("FCC_NAMEDIM$0 left behind");
                if (((Dimension)tr.GetObject(_dim, OpenMode.ForRead)).DimensionStyle != Seeded["JCB_NAMEDIM"]) fail.Add("the dimension left its style");
                tr.Commit();
            }
            Say(fail.Count == 0 ? "STYLE-NAMES-PASS" : "STYLE-NAMES-FAIL " + string.Join("; ", fail));
        }
    }
}
