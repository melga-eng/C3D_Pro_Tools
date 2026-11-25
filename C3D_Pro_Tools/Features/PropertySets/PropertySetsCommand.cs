using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using C3DProTools.Features.Shared;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

#if !PUBLIC   // full edition only (see Edition.cs)
[assembly: CommandClass(typeof(C3DProTools.Features.PropertySets.PropertySetsCommand))]
#endif

namespace C3DProTools.Features.PropertySets
{
    /// <summary>
    /// Property Sets (2026-11-25): the KSIADC property sets on a drawing. The window fills the same calls; C3DPROPSET runs them
    /// with no window (drawing tests):
    ///   Files "template=..;boq=..;programme=..;uniclass=..;boundary=..;area=..;networks=a,b;delete=CHE_*"  (saved in the drawing)
    ///   Import | Attach | Rules | Fill | All (Import, Attach, Rules, Fill, Check) | Check | Report
    ///   Assign "segment text" (construction IDs of that programme segment on the selected parts, defaults per part kind)
    ///   Boq "path" (follow the rules' items into a new BOQ and refill)
    /// </summary>
    public sealed class PropertySetsCommand
    {
        [CommandMethod("C3DPRO", "PropertySets", CommandFlags.Modal)]
        public void Window() => FormPropertySets.ShowTool();

        [CommandMethod("C3DPRO", "C3DPROPSET", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Run()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            var kw = new PromptKeywordOptions("\nProperty sets") { AllowNone = true };
            foreach (string k in new[] { "Files", "Import", "Attach", "Rules", "Fill", "All", "Check", "Report", "Assign", "Auto", "AutoApply", "FillSelected", "Boq" }) kw.Keywords.Add(k);
            kw.Keywords.Default = "Report";
            PromptResult kr = ed.GetKeywords(kw);
            if (kr.Status != PromptStatus.OK && kr.Status != PromptStatus.None) return;
            string mode = string.IsNullOrEmpty(kr.StringResult) ? "Report" : kr.StringResult;
            string arg = "";
            if (mode == "Files" || mode == "Assign" || mode == "Boq" || mode == "FillSelected")
            {
                PromptResult ar = ed.GetString(new PromptStringOptions(mode == "FillSelected" ? "\nPart names or network:NAME (Enter: the selected parts): " : $"\n{mode}: ") { AllowSpaces = true });
                if (ar.Status != PromptStatus.OK) return;
                arg = ar.StringResult.Trim().Trim('"');
            }
            var log = new StringBuilder();
            try
            {
                PsetSettings s = PropertySetsOp.Load(doc.Database);
                if (mode == "Files")
                {
                    ApplyFiles(s, arg);
                    PropertySetsOp.Save(doc, s);
                    log.AppendLine("Files saved in the drawing.");
                }
                PropertySetsOp.Sources src = PropertySetsOp.ReadSources(s);
                if (src.Notes.Length > 0) log.Append("Files:\n" + src.Notes);
                if (mode == "Import" || mode == "All") log.Append(PropertySetsOp.ImportDefinitions(doc, s));
                if (mode == "Attach" || mode == "All") log.Append(PropertySetsOp.Attach(doc));
                if (mode == "Rules" || mode == "All") { log.Append(PropertySetsOp.SuggestRules(doc.Database, s, src)); PropertySetsOp.Save(doc, s); }
                if (mode == "Fill" || mode == "All") log.Append(PropertySetsOp.Fill(doc, s, src));
                if (mode == "Boq")
                {
                    List<BoqItem> boq = PsetLogic.ParseBoq(XlsxReader.Read(arg).SelectMany(x => x.rows));
                    if (boq.Count == 0) throw new InvalidOperationException($"no pay items found in {arg}");
                    log.Append(PropertySetsOp.FollowBoq(s, boq, apply: true, out int unresolved));
                    if (unresolved > 0) throw new InvalidOperationException("the new BOQ was not taken");
                    s.BoqPath = arg;
                    PropertySetsOp.Save(doc, s);
                    src = PropertySetsOp.ReadSources(s);
                    log.Append(PropertySetsOp.Fill(doc, s, src));
                }
                if (mode == "Assign") log.Append(Assign(doc, s, src, arg));
                if (mode == "FillSelected")
                {
                    // "name, name" (drawing tests) or the pick set: those parts, in any network, rules suggested where missing.
                    var names = arg.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                    List<ObjectId> ids;
                    if (names.Count == 0)
                    {
                        // No names: the parts you selected before the command (review finding).
                        PromptSelectionResult pick = null;
                        try { pick = doc.Editor.SelectImplied(); } catch (Autodesk.AutoCAD.Runtime.Exception) { }
                        if (pick == null || pick.Status != PromptStatus.OK) throw new InvalidOperationException("select the parts first, or give their names");
                        ids = pick.Value.GetObjectIds().ToList();
                    }
                    else
                        using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        { ids = PropertySetsOp.ReadParts(tr, doc.Database, null).Where(p => names.Contains(p.Name, StringComparer.OrdinalIgnoreCase) || names.Contains("network:" + p.Network, StringComparer.OrdinalIgnoreCase)).Select(p => p.Id).ToList(); tr.Commit(); }
                    log.Append(PropertySetsOp.SuggestRules(doc.Database, s, src, ids));
                    PropertySetsOp.Save(doc, s);
                    log.Append(PropertySetsOp.Fill(doc, s, src, ids));
                }
                if (mode == "Auto" || mode == "AutoApply")
                {
                    log.Append(PropertySetsOp.AutoConstruction(doc, s, src, apply: mode == "AutoApply"));
                    PropertySetsOp.Save(doc, s);   // the learned key is kept in the drawing
                }
                if (mode == "Check" || mode == "All" || mode == "Report")
                {
                    List<PropertySetsOp.Finding> f = PropertySetsOp.Check(doc.Database, s, src);
                    log.AppendLine($"Check: {f.Select(x => x.Part.Id).Distinct().Count()} parts with problems, {f.Count} problems." +
                                   (PropertySetsOp.Unreadable > 0 ? $" {PropertySetsOp.Unreadable} parts or networks could not be read and were not checked." : ""));
                    foreach (IGrouping<string, PropertySetsOp.Finding> g in f.GroupBy(x => x.Part.Key + " :: " + x.Problem).OrderBy(g => g.Key))
                        log.AppendLine($"  {g.Count()} x {g.Key}");
                }
                if (mode == "Report")
                {
                    log.AppendLine($"Networks filled: {(s.Networks.Count == 0 ? "(none chosen)" : string.Join(", ", s.Networks))}");
                    log.AppendLine("Networks in the drawing: " + string.Join(", ", PropertySetsOp.Networks(doc.Database).Select(n => $"{n.name} ({n.parts})")));
                    foreach (PsetRule r in s.Rules)
                        log.AppendLine($"  rule {r.Key}: EF {r.Ef}, Ss {r.Ss}, Pr {r.Pr}, BOQ {PsetLogic.BoqValue(r.BoqInside)} / outside {PsetLogic.BoqValue(r.BoqOutside)}, NRM {r.Nrm}, Eng {r.Engineering}");
                    // One part of each type as the drawing holds it (what Navisworks and the IFC export will read).
                    using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                    {
                        foreach (PsetPart p in PropertySetsOp.ReadParts(tr, doc.Database, s.Networks).GroupBy(x => x.Key).Select(g => g.OrderByDescending(x => (PropertySetsOp.Values(tr, doc.Database, x.Id)[Ksi.Construction] ?? "").Length > 0).First()))
                        {
                            log.AppendLine($"  sample {p.Key} ({p.Handle}):");
                            foreach (KeyValuePair<string, string> v in PropertySetsOp.Values(tr, doc.Database, p.Id))
                                log.AppendLine($"    {PropertySetsOp.Short(v.Key)} = {v.Value ?? "(no set)"}");
                        }
                        tr.Commit();
                    }
                }
            }
            catch (System.Exception ex)
            {
                C3DProLogger.Error("C3DPROPSET failed", ex);
                log.AppendLine($"C3DPROPSET failed: {ex.Message}");
            }
            ed.WriteMessage("\n" + RunReport.Write(log.ToString(), "C3DPROPSET", mode) + "\n");
        }

        internal static void ApplyFiles(PsetSettings s, string arg)
        {
            foreach (string part in arg.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = part.Substring(0, eq).Trim().ToLowerInvariant(), v = part.Substring(eq + 1).Trim().Trim('"');
                switch (k)
                {
                    case "template": s.TemplatePath = v; break;
                    case "boq": s.BoqPath = v; break;
                    case "programme": s.ProgrammePath = v; break;
                    case "uniclass": s.UniclassFolder = v; break;
                    case "boundary": s.BoundaryPath = v; break;
                    case "boundarylayer": s.BoundaryLayer = v; break;
                    case "area": s.EngineeringArea = v; break;
                    case "networks": s.Networks = v.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(); break;
                    case "alignments": s.AlignmentsPath = v; break;
                    case "maxoffset": s.MaxOffset = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture); break;
                    case "delete": s.DeleteSets = v.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(); break;
                    default: throw new InvalidOperationException($"unknown setting \"{k}\"");
                }
            }
        }

        /// <summary>Assign: the segment whose name contains the text; the selected parts (or, with none selected, every part of the filled networks).</summary>
        private static string Assign(Document doc, PsetSettings s, PropertySetsOp.Sources src, string segmentText)
        {
            // "segment | name, name": only the parts of those names (drawing tests), else the selection or every part.
            string[] names = null;
            if (segmentText.Contains("|"))
            {
                names = segmentText.Substring(segmentText.IndexOf('|') + 1).Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                segmentText = segmentText.Substring(0, segmentText.IndexOf('|')).Trim();
            }
            List<(string segment, List<Activity> activities)> segs = PsetLogic.Segments(src.Programme)
                .Where(x => x.segment.IndexOf(segmentText, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (segs.Count == 0) return $"Assign: no programme segment contains \"{segmentText}\". Nothing was changed.\n";
            if (segs.Count > 1) return $"Assign: {segs.Count} segments contain \"{segmentText}\": {string.Join(" | ", segs.Take(5).Select(x => x.segment))}. Be more exact. Nothing was changed.\n";
            List<Activity> acts = segs[0].activities;
            List<ObjectId> ids;
            PromptSelectionResult sel = null;
            try { sel = doc.Editor.SelectImplied(); } catch (Autodesk.AutoCAD.Runtime.Exception) { /* no pick set (background console) */ }
            if (names != null)
                using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                { ids = PropertySetsOp.ReadParts(tr, doc.Database, s.Networks).Where(p => names.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).Select(p => p.Id).ToList(); tr.Commit(); }
            else if (sel != null && sel.Status == PromptStatus.OK) ids = sel.Value.GetObjectIds().ToList();
            else
                using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                { ids = PropertySetsOp.ReadParts(tr, doc.Database, s.Networks).Select(p => p.Id).ToList(); tr.Commit(); }
            return $"Segment {segs[0].segment}:\n  " +
                   PropertySetsOp.AssignConstruction(doc, ids, p => acts.Where(a => PsetLogic.TakesByDefault(a, p.Structure)).Select(a => a.Id), s, src);
        }
    }
}
