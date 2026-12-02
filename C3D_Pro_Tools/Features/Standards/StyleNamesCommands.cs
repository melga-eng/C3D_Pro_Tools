using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

#if !PUBLIC
[assembly: CommandClass(typeof(C3DProTools.Features.Standards.StyleNamesCommands))]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("StyleNamesFixture")]
#endif

namespace C3DProTools.Features.Standards
{
#if !PUBLIC
    /// <summary>
    /// Style names without the window (the same operation the window runs), from a settings JSON:
    /// C3DPROSTYLENAMES on the current drawing (report, or change it as one UNDO step), C3DPROSTYLENAMESBATCH on drawings that
    /// are not open (report, or save renamed copies in the output folder). Every line starts with "STYLE-NAMES".
    /// </summary>
    public sealed class StyleNamesCommands
    {
        /// <summary>A plan the window reviewed, applied by <c>C3DPROSTYLENAMESAPPLY</c> so the whole change is one UNDO step.</summary>
        internal static StyleNamesPlan Pending;
        internal static OpResult LastResult;

        /// <summary>The window. One drawing: the reviewed plan is applied by C3DPROSTYLENAMESAPPLY after it closes (one UNDO step).</summary>
        [CommandMethod("C3DPRO", "StyleNames", CommandFlags.Session)]
        public void Window()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            try
            {
                using (FormStyleNames f = new FormStyleNames(doc))
                {
                    Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(f);
                    if (f.Approved == null || doc == null) return;
                    Pending = f.Approved;
                    doc.SendStringToExecute("C3DPROSTYLENAMESAPPLY ", true, false, false);
                }
            }
            catch (System.Exception ex)
            {
                C3DProLogger.Error("Style names window failed", ex);
                doc?.Editor.WriteMessage("\nStyle Names error: " + ex.Message);
            }
        }

        [CommandMethod("C3DPRO", "C3DPROSTYLENAMES", CommandFlags.Modal)]
        public void Current()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Editor ed = doc?.Editor;
            if (ed == null) return;
            PromptResult prompt = ed.GetString(new PromptStringOptions("\nStyle names settings JSON: ") { AllowSpaces = true });
            if (prompt.Status != PromptStatus.OK) return;
            void Say(string s) => ed.WriteMessage("\nSTYLE-NAMES " + s);
            try
            {
                StyleNamesSettings settings = StyleNamesSettings.Load(StyleBatchSettings.ResolveSettingsPath(prompt.StringResult, doc.Database.Filename));
                StyleSession session = new StyleSession(doc.Database);
                session.Reload();
                Say($"styles {session.Items.Count}");
                foreach (FoundPrefix f in StyleNameRules.FindPrefixes(StyleNames.Entries(session), settings.Rule.NewPrefix))
                    Say($"prefix | {f.Label} | {f.Styles} styles | {f.Kinds} kinds | {(f.Suggested ? "suggested" : f.IsTarget ? "target" : "-")} | {string.Join(" ; ", f.Examples)}");
                StyleNamesPlan plan = StyleNames.Plan(session, settings.Rule);
                Say($"plan | rename {plan.Count(StyleNameAct.Rename)} | merge {plan.Count(StyleNameAct.Merge)} | suffix {plan.Count(StyleNameAct.Suffix)} | looks different {plan.LooksDifferent}");
                foreach (StyleNameDecision d in plan.Decisions) Say("decision | " + StyleNames.Line(d));
                if (!settings.Apply) return;
                OpResult result = StyleNames.Apply(plan, Say);
                foreach (string line in result.Log) Say("result | " + line);
                Say($"done | changed {result.Changed} | skipped {result.Skipped} | failed {result.Failed} | styles now {session.Items.Count}");
            }
            catch (System.Exception ex) { Say("failed: " + ex.Message); C3DProLogger.Error("Style names failed", ex); }
        }

        [CommandMethod("C3DPRO", "C3DPROSTYLENAMESAPPLY", CommandFlags.Modal | CommandFlags.NoHistory)]
        public void ApplyPending()
        {
            StyleNamesPlan plan = Pending;
            Pending = null;
            if (plan == null) return;
            Editor ed = AcadApp.DocumentManager.MdiActiveDocument?.Editor;
            try
            {
                LastResult = StyleNames.Apply(plan);
                ed?.WriteMessage($"\nStyle names: {LastResult.Changed} changed, {LastResult.Skipped} skipped, {LastResult.Failed} not done. UNDO puts it all back.");
                FormStyleNames.ShowResult(LastResult);
            }
            catch (System.Exception ex)
            {
                LastResult = new OpResult("Style names") { Failed = 1 };
                LastResult.Log.Add("Failed: " + ex.Message);
                C3DProLogger.Error("Style names apply failed", ex);
                ed?.WriteMessage("\nStyle names failed: " + ex.Message);
            }
        }

        [CommandMethod("C3DPRO", "C3DPROSTYLENAMESBATCH", CommandFlags.Session)]
        public void Batch()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Editor ed = doc?.Editor;
            if (ed == null) return;
            PromptResult prompt = ed.GetString(new PromptStringOptions("\nStyle names batch settings JSON: ") { AllowSpaces = true });
            if (prompt.Status != PromptStatus.OK) return;
            void Say(string s) => ed.WriteMessage("\nSTYLE-NAMES " + s);
            try
            {
                StyleNamesSettings settings = StyleNamesSettings.Load(StyleBatchSettings.ResolveSettingsPath(prompt.StringResult, doc.Database.Filename));
                List<string> files = settings.DrawingFiles();
                List<List<StyleNameEntry>> names = new List<List<StyleNameEntry>>();
                foreach (string f in files)
                {
                    try { names.Add(StyleNames.ReadNames(f)); }
                    catch (System.Exception ex) { Say($"names | {Path.GetFileName(f)} | could not be read: {ex.Message}"); }
                }
                foreach (var (f, drawings) in StyleNameRules.FindPrefixes(names, settings.Rule.NewPrefix))
                    Say($"prefix | {f.Label} | {drawings} of {files.Count} drawings | {f.Styles} styles | {(f.Suggested ? "suggested" : f.IsTarget ? "target" : "-")} | {string.Join(" ; ", f.Examples)}");
                List<StyleNamesFileResult> results = new List<StyleNamesFileResult>();
                foreach (StyleNamesFileResult r in StyleNamesBatch.Run(settings, s => C3DProLogger.Info("Style names batch: " + s)))
                {
                    results.Add(r);
                    Say("drawing | " + r.Summary());
                    foreach (string line in r.Lines) Say("  " + line);
                }
                Say($"batch done | {results.Count(r => r.Status.StartsWith("Done", StringComparison.Ordinal))} done | " +
                    $"{results.Count(r => r.Status.StartsWith("Planned", StringComparison.Ordinal))} planned | " +
                    $"{results.Count(r => r.Status.StartsWith("Skipped", StringComparison.Ordinal))} skipped | " +
                    $"{results.Count(r => r.Status.StartsWith("Failed", StringComparison.Ordinal))} failed");
            }
            catch (System.Exception ex) { Say("failed: " + ex.Message); C3DProLogger.Error("Style names batch failed", ex); }
        }
    }
#endif
}
