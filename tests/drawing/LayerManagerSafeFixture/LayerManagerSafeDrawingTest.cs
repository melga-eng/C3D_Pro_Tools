using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices.Styles;
using Autodesk.Civil.Settings;
using C3DProTools.Features.Standards;
using App = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.LayerManagerSafeDrawingTest))]

namespace C3DProTools.DrawingTests
{
    // Runs ONLY on the disposable copy made by tools/drawing-test.ps1. The .scr brackets the actual registered
    // C3DPROLAYERMGR Report/Purge commands, including their full report-writing and post-change reads.
    public sealed class LayerManagerSafeDrawingTest
    {
        private static Document Doc => App.DocumentManager.MdiActiveDocument;
        private static readonly Stopwatch Clock = new();
        private static readonly List<string> Failures = new();
        private static Dictionary<string, ObjectId> Before;
        private static List<string> Seeded;
        private static string Source, Target, Unused;
        private static int BeforeLayers, AfterLayers;

        private static void Require(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException(reason);
        }
        private static void Check(Action action)
        {
            try { action(); }
            catch (Exception ex) { Failures.Add(ex.Message); Doc.Editor.WriteMessage("\nLAYER-SAFE-FAIL: " + ex.Message + "\n"); }
        }
        private static void Say(string message) => Doc.Editor.WriteMessage("\nLAYER-SAFE " + message + "\n");
        private static string Ms => Clock.Elapsed.TotalMilliseconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        [CommandMethod("C3DPROLAYERSAFEPREPARE", CommandFlags.Modal)]
        public void Prepare()
        {
            Failures.Clear(); Before = null; Seeded = new List<string>();
            Check(() =>
            {
                Require(System.IO.Path.GetFileName(Doc.Name).Equals("test.dwg", StringComparison.OrdinalIgnoreCase) &&
                    System.IO.Path.GetDirectoryName(Doc.Name).Contains("c3dpro-test-", StringComparison.OrdinalIgnoreCase),
                    "fixture must run on tools/drawing-test.ps1's disposable test.dwg copy");
                string prefix = "C3DPRO_LSAFE_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                using (Doc.LockDocument())
                using (Transaction tr = Doc.Database.TransactionManager.StartTransaction())
                {
                    Database db = Doc.Database;
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                    string Layer(string suffix, bool civil = true)
                    {
                        string name = prefix + "_" + suffix;
                        var record = new LayerTableRecord { Name = name };
                        lt.Add(record); tr.AddNewlyCreatedDBObject(record, true);
                        if (civil) Seeded.Add(name);
                        return name;
                    }
                    var styles = CivilDocument.GetCivilDocument(db).Styles;
                    var surface = (SurfaceStyle)tr.GetObject(styles.SurfaceStyles.Add(prefix + "_Surface"), OpenMode.ForWrite);
                    Source = Layer("Plan");
                    surface.GetDisplayStylePlan((SurfaceDisplayStyleType)Enum.GetValues(typeof(SurfaceDisplayStyleType)).GetValue(0)).Layer = Source;
                    var model = surface.GetDisplayStyleModel((SurfaceDisplayStyleType)Enum.GetValues(typeof(SurfaceDisplayStyleType)).GetValue(0));
                    model.Layer = Layer("ModelInvisible"); model.Visible = false;
                    surface.GetDisplayStyleSection().Layer = Layer("Section");
                    var view = (ProfileViewStyle)tr.GetObject(styles.ProfileViewStyles.Add(prefix + "_View"), OpenMode.ForWrite);
                    view.GetDisplayStylePlan((ProfileViewDisplayStyleType)Enum.GetValues(typeof(ProfileViewDisplayStyleType)).GetValue(0)).Layer = Layer("ProfileView");
                    var marker = (MarkerStyle)tr.GetObject(styles.MarkerStyles.Add(prefix + "_Marker"), OpenMode.ForWrite);
                    marker.MarkerDisplayStyleProfile.Layer = Layer("MarkerProperty");
                    var plot = (GroupPlotStyle)tr.GetObject(styles.GroupPlotStyles.Add(prefix + "_GroupPlot"), OpenMode.ForWrite);
                    plot.GetDisplayPlan((GroupPlotDisplayStyleType)Enum.GetValues(typeof(GroupPlotDisplayStyleType)).GetValue(0)).Layer = Layer("GroupPlot");
                    var label = (LabelStyle)tr.GetObject(styles.LabelStyles.GeneralNoteLabelStyles.Add(prefix + "_Label"), OpenMode.ForWrite);
                    label.Properties.Label.Layer.Value = Layer("Label");
                    var child = (LabelStyle)tr.GetObject(label.AddChild(prefix + "_Child"), OpenMode.ForWrite);
                    child.Properties.Label.Layer.Value = Layer("ChildLabel");
                    var band = (ProfileDataBandStyle)tr.GetObject(styles.BandStyles.ProfileViewProfileDataBandStyles.Add(prefix + "_Band"), OpenMode.ForWrite);
                    band.GetDisplayStylePlan((ProfileDataDisplayStyleType)Enum.GetValues(typeof(ProfileDataDisplayStyleType)).GetValue(0)).Layer = Layer("BandDisplay");
                    Require(!band.TitleTextLabelStyleId.IsNull, "new band has no embedded title label style");
                    var title = (LabelStyle)tr.GetObject(band.TitleTextLabelStyleId, OpenMode.ForWrite);
                    title.Properties.Label.Layer.Value = Layer("BandTitleLabel");
                    var table = (Autodesk.Civil.DatabaseServices.Styles.TableStyle)tr.GetObject(styles.TableStyles.AlignmentLineTableStyles.Add(prefix + "_Table"), OpenMode.ForWrite);
                    table.DataTextDisplayStylePlan.Layer = Layer("TableProperty");
                    var pipe = (PressurePipeStyle)tr.GetObject(styles.GetPressurePipeStyles().Add(prefix + "_Pressure"), OpenMode.ForWrite);
                    pipe.GetDisplayStyleModel().Layer = Layer("Pressure");
                    var objectLayers = CivilDocument.GetCivilDocument(db).Settings.DrawingSettings.ObjectLayerSettings;
                    var setting = objectLayers.GetObjectLayerSetting((SettingsObjectLayerType)Enum.GetValues(typeof(SettingsObjectLayerType)).GetValue(0));
                    string settingLayer = Layer("ObjectSetting");
                    setting.LayerId = lt[settingLayer];
                    Unused = Layer("Unused", false); Target = Layer("Target", false);
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    var line = new Line(Point3d.Origin, new Point3d(1, 1, 0)) { Layer = Target };
                    ms.AppendEntity(line); tr.AddNewlyCreatedDBObject(line, true);
                    tr.Commit();
                }
                using (Doc.LockDocument())
                using (Transaction tr = Doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    CivilStyleLayers civil = CivilStyleLayers.Read(tr, Doc.Database);
                    Require(civil.IncompleteReason == null, civil.Errors.Count + " unreadable: " + string.Join(" | ", civil.Errors.Take(25)));
                    var names = new HashSet<string>(civil.Names, StringComparer.OrdinalIgnoreCase);
                    foreach (string seeded in Seeded) Require(names.Contains(seeded), "reader missed seeded Civil layer " + seeded);
                    var lt = (LayerTable)tr.GetObject(Doc.Database.LayerTableId, OpenMode.ForRead);
                    BeforeLayers = lt.Cast<ObjectId>().Count();
                    Before = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                    foreach (string name in names)
                    {
                        Require(lt.Has(name), "Civil style references a missing layer before Purge: " + name);
                        Before.Add(name, lt[name]);
                        Say("PROTECT " + name + ": " + civil.Reason(name));
                    }
                    tr.Commit();
                }
                Say($"before: {BeforeLayers} layers; {Before.Count} Civil-referenced; {Seeded.Count} seeded reference cases");
            });
            Clock.Restart();
        }

        [CommandMethod("C3DPROLAYERSAFEREPORTEDBEFORE", CommandFlags.Modal)]
        public void ReportedBefore() { Say("Report before Purge ms=" + Ms); Clock.Restart(); }

        [CommandMethod("C3DPROLAYERSAFEPURGED", CommandFlags.Modal)]
        public void Purged()
        {
            Say("Purge first run ms=" + Ms);
            Check(() =>
            {
                VerifyReferences();
                using (Doc.LockDocument())
                using (Transaction tr = Doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(Doc.Database.LayerTableId, OpenMode.ForRead);
                    AfterLayers = lt.Cast<ObjectId>().Count();
                    Require(!lt.Has(Unused), "Purge left the ordinary seeded unused layer behind");
                    var civil = CivilStyleLayers.Read(tr, Doc.Database);
                    LayerFacts fact = LayerManager.Read(tr, Doc.Database, civil).Single(f => f.Name == Source);
                    Require(fact.Objects == 0 && !fact.Unused && fact.CivilUse.StartsWith("used by Civil 3D style "), "Report does not explain the style-only layer");
                    LayerMapRow row = LayerMap.Scan(tr, Doc.Database, new List<string>(), new Dictionary<string, string>(), false, civil).Single(r => r.Layer == Source);
                    Require(row.Objects == 0 && row.Why.Contains("used by Civil 3D style "), "Names table does not explain the style-only layer");
                    tr.Commit();
                }
                string report = LayerMap.Apply(Doc, new List<LayerMapRow> { new() { Layer = Source, Target = Target, Tick = true } });
                Say(report);
                Require(report.Contains("0 object(s)") && report.Contains("used by Civil 3D style ") && report.Contains("0 old layer(s) deleted"), "Names report lost the style reason or counted an erase");
                // The missing-target/rename branch must preserve the original style layer name too.
                report = LayerMap.Apply(Doc, new List<LayerMapRow> { new() { Layer = Source, Target = Source + "_NEW", Tick = true } });
                Require(report.Contains("used by Civil 3D style ") && report.Contains("0 layer(s) renamed"), "Names renamed a style-only layer");
                report = LayerManager.Delete(Doc, Seeded);
                Require(report.StartsWith("Deleted 0 unused layer(s).") && report.Contains("used by Civil 3D style "), "Delete write-time guard did not protect the seeded layers");
                VerifyReferences();
                Say($"after: {AfterLayers} layers; deleted {BeforeLayers - AfterLayers}; protected {Before.Count} (before/after)");
            });
        }

        private static void VerifyReferences()
        {
            Require(Before != null, "Prepare did not record the Civil layer set");
            using (Doc.LockDocument())
            using (Transaction tr = Doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var lt = (LayerTable)tr.GetObject(Doc.Database.LayerTableId, OpenMode.ForRead);
                foreach (var layer in Before)
                    Require(lt.Has(layer.Key) && lt[layer.Key] == layer.Value && !layer.Value.IsErased, "protected layer erased or replaced: " + layer.Key);
                var civil = CivilStyleLayers.Read(tr, Doc.Database);
                Require(civil.IncompleteReason == null, civil.IncompleteReason);
                var current = new HashSet<string>(civil.Names, StringComparer.OrdinalIgnoreCase);
                Require(current.SetEquals(Before.Keys), "Civil style layer names changed after Purge/Names");
                foreach (string name in current) Require(lt.Has(name), "Civil style layer no longer exists: " + name);
                tr.Commit();
            }
        }

        [CommandMethod("C3DPROLAYERSAFESTARTAFTER", CommandFlags.Modal)]
        public void StartAfter() { Check(VerifyReferences); Clock.Restart(); }

        [CommandMethod("C3DPROLAYERSAFEREPORTEDAFTER", CommandFlags.Modal)]
        public void ReportedAfter() { Say("Report after Purge ms=" + Ms); Clock.Restart(); }

        [CommandMethod("C3DPROLAYERSAFEVERIFY", CommandFlags.Modal)]
        public void Verify()
        {
            Say("Purge second run ms=" + Ms);
            Check(VerifyReferences);
            if (Failures.Count == 0) Doc.Editor.WriteMessage("\nLAYER-SAFE-PASS\n");
            else Doc.Editor.WriteMessage("\nLAYER-SAFE-FAIL: " + string.Join("; ", Failures) + "\n");
        }
    }
}
