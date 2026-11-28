using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;
using C3DProTools.ProfileTool;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

[assembly: CommandClass(typeof(C3DProTools.DrawingTests.ProfileManagerDrawingTest))]

namespace C3DProTools.DrawingTests;

/// <summary>Test-only assembly. Run only through drawing-test.ps1 on its disposable TEST DRAWING copy.
/// Fixtures are created under a real drawing alignment. Every assertion reopens the committed database.</summary>
public sealed class ProfileManagerDrawingTest
{
    private static Document Doc => AcApp.DocumentManager.MdiActiveDocument;
    private static CivilDocument Civil => CivilDocument.GetCivilDocument(Doc.Database);
    private static string _prefix, _a, _b, _c, _alignment, _style, _labels, _layer, _copy;
    private static string _beforeUndoA, _beforeUndoB;
    private static bool _corePassed, _failed, _undo2Passed;

    private static void Require(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    private static void Log(string text) { Trail(text); Doc.Editor.WriteMessage("\n" + text); }
    // Written straight to disk: accoreconsole loses its buffered log when Civil 3D crashes natively.
    private static void Trail(string text)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Doc.Name) ?? "", "trail.txt"), DateTime.Now.ToString("HH:mm:ss ") + text + Environment.NewLine); }
        catch (Exception) { }
    }
    private static void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { _failed = true; Log("PROFILE-MGR-FAIL: " + ex); }
    }
    private static T Read<T>(Func<Transaction, T> read)
    {
        using var tr = Doc.Database.TransactionManager.StartTransaction();
        return read(tr);
    }
    private static ObjectId Id(string handle) => Doc.Database.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0);
    private static Profile Profile(Transaction tr, string handle) => (Profile)tr.GetObject(Id(handle), OpenMode.ForRead);
    private static ProfileManageSettings Settings(ProfileManageAction action, params string[] handles) => new()
    { Drawing = Doc.Name, Action = action, Handles = handles.ToList(), AcceptNameWarnings = true };
    private static ProfileManageResult Run(ProfileManageSettings s, int done)
    {
        Trail($"RUN {s.Action} handles={string.Join(",", s.Handles)} edits={s.Edits.Count} style={s.Style} labels={s.LabelSet} layer={s.Layer}");
        var result = ProfileOperations.Manage(Doc, s);
        Log(result.Text());
        Require(result.Done == done, $"Expected {done} changed; got {result.Done}: {result.Text()}");
        Require(!result.Items.Any(i => i.Status is "Rolled back" or "Rejected" or "Warning"), "Rejected/rollback/undo warning: " + result.Text());
        return result;
    }
    private static string Name(string handle) => Read(tr => Profile(tr, handle).Name);
    private static string Description(string handle) => Read(tr => Profile(tr, handle).Description);

    [CommandMethod("C3DPROPROFILEMGRTEST", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
    public void Test() => Guard(() =>
    {
        _failed = false; _corePassed = false;
        _prefix = "PM_FIX_" + Guid.NewGuid().ToString("N")[..8];
        Seed();
        using (Doc.LockDocument()) using (var probe = Doc.Database.TransactionManager.StartTransaction()) { probe.Commit(); }
        Read(tr =>
        {
            int checkedProfiles = 0;
            foreach (ObjectId aid in Civil.GetAlignmentIds())
                foreach (ObjectId pid in ((Alignment)tr.GetObject(aid, OpenMode.ForRead)).GetProfileIds())
                {
                    var p = (Autodesk.Civil.DatabaseServices.Profile)tr.GetObject(pid, OpenMode.ForRead);
                    // Regression: no-source and type-inapplicable getters must not prevent listing the drawing.
                    _ = ProfileRead.DataSourceId(p);
                    _ = ProfileRead.Offset(p); _ = ProfileRead.UpdateMode(p);
                    _ = ProfileRead.StartingStation(p); _ = ProfileRead.EndingStation(p);
                    _ = ProfileRead.EntityCount(p); _ = ProfileRead.PviCount(p);
                    checkedProfiles++;
                }
            Require(ProfileRead.DataSourceId(Profile(tr, _a)).IsNull, "New layout fixture should have no data source.");
            Require(ProfileRead.UpdateMode(Profile(tr, _a)) == null && ProfileRead.Offset(Profile(tr, _a)) == null,
                "Layout profile must not be assigned a guessed surface update mode or offset.");
            Log($"PROFILE-MGR-METADATA-CHECKED: {checkedProfiles} profiles; no-source layout read returned null safely.");
            return true;
        });
        using (Doc.LockDocument()) using (var probe = Doc.Database.TransactionManager.StartTransaction()) { probe.Commit(); }
        var scan = ProfileScanner.Scan(Doc.Database, Civil);
        using (Doc.LockDocument()) using (var probe = Doc.Database.TransactionManager.StartTransaction()) { probe.Commit(); }
        int manual = Read(tr => Civil.GetAlignmentIds().Cast<ObjectId>().Sum(id =>
            ((Alignment)tr.GetObject(id, OpenMode.ForRead)).GetProfileIds().Count));
        Require(scan.Rows.Count == manual, "Scanner did not list every alignment profile.");
        Require(scan.Rows.Single(r => r.Handle == _a).Type == ProfileType.FG, "TOP/layout fixture not listed.");

        // One inline rename, plus the operation's warning/acknowledgement contract.
        var one = Settings(ProfileManageAction.Edit);
        one.Edits.Add(new() { Handle = _a, Name = _prefix + "_TOP_renamed" });
        one.AcceptNameWarnings = false;
        var preview = ProfileOperations.Manage(Doc, one, false);
        Require(preview.Items.Single().Warnings.Count > 0, "Name-based TOP/tool warning absent.");
        Require(ProfileOperations.Manage(Doc, one).Done == 0, "Unacknowledged rename was applied.");
        one.AcceptNameWarnings = true; Run(one, 1);
        Require(Name(_a) == one.Edits[0].Name, "Inline name not retained.");

        // Several names planned together using actual alignment/type/surface tokens.
        var batch = Settings(ProfileManageAction.Rename, _a, _b, _c);
        batch.Rename.Pattern = "{alignment}-{type}-{surface}-{name}-batch";
        var expected = ProfileOperations.Manage(Doc, batch, false).Items.ToDictionary(i => i.Handle, i => i.NewName);
        Run(batch, 3);
        foreach (var kv in expected) Require(Name(kv.Key) == kv.Value, "Pattern result differs: " + kv.Key);

        string aName = Name(_a), bName = Name(_b), cName = Name(_c);
        var clash = Settings(ProfileManageAction.Rename, _a, _b); clash.Rename.Pattern = "SameName";
        var clashes = Run(clash, 0);
        Require(clashes.Items.All(i => i.Status == "Skipped" && i.Message.Length > 0), "Batch clash not reported per profile.");
        Require(Name(_a) == aName && Name(_b) == bName, "Clash partially renamed profiles.");
        var occupied = Settings(ProfileManageAction.Edit); occupied.Edits.Add(new() { Handle = _a, Name = cName });
        Run(occupied, 0); Require(Name(_a) == aName, "Untouched profile's name was reused.");
        var invalid = Settings(ProfileManageAction.Edit); invalid.Edits.Add(new() { Handle = _a, Name = "Bad/Name" });
        Run(invalid, 0); Require(Name(_a) == aName, "Invalid name applied.");
        // Civil 3D itself allows duplicate profile names on one alignment (seen on TEST DRAWING, 2026-11-28);
        // the tool's own plan is what refuses them, checked by the clash/occupied runs above.

        // Two-phase swaps exercise names which cannot be assigned in a naive loop.
        var swap = Settings(ProfileManageAction.Edit);
        swap.Edits.Add(new() { Handle = _a, Name = bName }); swap.Edits.Add(new() { Handle = _b, Name = aName });
        Run(swap, 2); Require(Name(_a) == bName && Name(_b) == aName, "Swap differs after re-read.");

        var properties = Settings(ProfileManageAction.Rename, _a, _b, _c);
        properties.Style = _style; properties.LabelSet = _labels; properties.Layer = _layer;
        Run(properties, 3);
        Read(tr =>
        {
            var set = (ProfileLabelSetStyle)tr.GetObject(Civil.Styles.LabelSetStyles.ProfileLabelSetStyles[_labels], OpenMode.ForRead);
            Require(set.Count > 0, "Fixture label set must be nonempty to exercise actual label creation.");
            foreach (string h in new[] { _a, _b, _c })
            {
                var p = Profile(tr, h); Require(p.StyleName == _style && p.Layer == _layer, "Style/layer not retained.");
                var al = (Alignment)tr.GetObject(p.AlignmentId, OpenMode.ForRead);
                foreach (var view in ProfileLabels.Views(tr, al))
                {
                    Require(ProfileLabels.Groups(view, p.ObjectId).Count > 0, "Label set made no groups in " + view.Name);
                    Require(ProfileLabels.Equivalent(ProfileLabels.Read(tr, view, p.ObjectId), ProfileLabels.FromSet(set)), "Label-set definition differs after re-read.");
                }
            }
            return true;
        });
        var description = Settings(ProfileManageAction.Edit); description.Edits.Add(new() { Handle = _a, Description = "Profile Manager drawing fixture" });
        description.Edits.Add(new() { Handle = _b, Description = "TOP copy description" });
        Run(description, 2); Require(Description(_a) == description.Edits[0].Description && Description(_b) == "TOP copy description", "Description not retained.");

        Require(Name(_b).Contains("TOP"), "Copy source should be the named TOP profile after swapping.");
        var copied = Run(Settings(ProfileManageAction.Copy, _b), 1); _copy = copied.Items.Single().NewHandle;
        Read(tr =>
        {
            var source = Profile(tr, _b); var copy = Profile(tr, _copy);
            Require(source.AlignmentId == copy.AlignmentId && source.StyleId == copy.StyleId && source.LayerId == copy.LayerId &&
                source.Description == copy.Description && source.Entities.Count == copy.Entities.Count && source.PVIs.Count == copy.PVIs.Count,
                "Layout copy changed alignment/style/layer/description/geometry counts.");
            for (int i = 0; i < source.PVIs.Count; i++)
                Require(Math.Abs(source.PVIs[i].RawStation - copy.PVIs[i].RawStation) < 1e-7 &&
                    Math.Abs(source.PVIs[i].Elevation - copy.PVIs[i].Elevation) < 1e-7, "Layout copy PVIs differ.");
            var al = (Alignment)tr.GetObject(source.AlignmentId, OpenMode.ForRead);
            foreach (var v in ProfileLabels.Views(tr, al))
                Require(ProfileLabels.Equivalent(ProfileLabels.Read(tr, v, source.ObjectId), ProfileLabels.Read(tr, v, copy.ObjectId)), "Copy labels differ.");
            return true;
        });
        var delete = Settings(ProfileManageAction.Delete, _copy);
        var deletePreview = ProfileOperations.Manage(Doc, delete, false);
        Require(deletePreview.Items.Single().Uses.Any(u => u.Contains("profile view")), "Delete preview omitted the profile view usage.");
        Run(delete, 1);
        Require(Id(_copy).IsErased, "Deleted profile still exists.");
        Require(!Id(_alignment).IsErased && Read(tr => tr.GetObject(Id(_alignment), OpenMode.ForRead) is Alignment), "Delete erased the alignment.");
        // Passing an alignment handle to the profile operation must always be rejected.
        var wrongKind = Run(Settings(ProfileManageAction.Delete, _alignment), 0);
        Require(wrongKind.Items.Single().Status == "Skipped" && !Id(_alignment).IsErased, "Alignment handle was treated as a profile.");
        CheckLayoutCurveCopies();

        // Real data reference only. Never fake a reference flag to claim API protection was tested.
        var reference = scan.Rows.FirstOrDefault(r => r.IsReference);
        if (reference == null) Log("PROFILE-MGR-NOTE: No data-reference profile in this drawing; reference refusal NOT CHECKED.");
        else
        {
            string original = Name(reference.Handle), desc = Description(reference.Handle);
            var edit = Settings(ProfileManageAction.Edit); edit.Edits.Add(new() { Handle = reference.Handle, Name = _prefix + "_reference", Description = "must not apply" });
            foreach (var request in new[] { edit, Settings(ProfileManageAction.Copy, reference.Handle), Settings(ProfileManageAction.Delete, reference.Handle) })
            {
                var refused = Run(request, 0);
                Require(refused.Items.Single().Status == "Skipped" && refused.Items.Single().Message.Contains("reference", StringComparison.OrdinalIgnoreCase), "Reference refusal reason missing.");
            }
            Require(Name(reference.Handle) == original && Description(reference.Handle) == desc, "Reference changed.");
        }
        CheckLockedLayer();
        // Existing EGs are scanned using their actual source. Surface-copy verification is conditional on source availability.
        var eg = ProfileScanner.Scan(Doc.Database, Civil).Rows.FirstOrDefault(r => r.Type == ProfileType.EG && r.ReadOnlyReason.Length == 0 && !r.IsEmpty && r.Match == "source ID");
        if (eg == null) Log("PROFILE-MGR-NOTE: No editable nonempty EG with source ID; EG copy NOT CHECKED.");
        else
        {
            var egCopy = ProfileOperations.Manage(Doc, Settings(ProfileManageAction.Copy, eg.Handle));
            if (egCopy.Done == 1)
            {
                string h = egCopy.Items.Single().NewHandle;
                Require(Read(tr =>
                {
                    var copy = Profile(tr, h); var source = Profile(tr, eg.Handle);
                    ObjectId copyId = ProfileRead.DataSourceId(copy), sourceId = ProfileRead.DataSourceId(source);
                    double? copyOffset = ProfileRead.Offset(copy), sourceOffset = ProfileRead.Offset(source);
                    return !copyId.IsNull && !sourceId.IsNull && copyId == sourceId && copy.ProfileType == ProfileType.EG &&
                        copyOffset.HasValue && sourceOffset.HasValue && copyOffset == sourceOffset;
                }), "EG copy changed source/offset/type or required metadata is unavailable.");
                Run(Settings(ProfileManageAction.Delete, h), 1);
                Log("PROFILE-MGR-NOTE: EG copy and deletion checked.");
            }
            else Log("PROFILE-MGR-NOTE: EG copy refused, not claimed as passed: " + egCopy.Text());
        }
        _corePassed = true;
        Log("PROFILE-MGR-CORE-CHECKED: core operations verified; undo checks follow.");
    });

    private static void Seed()
    {
        using (Doc.LockDocument())
        using (var tr = Doc.Database.TransactionManager.StartTransaction())
        {
            Alignment al = Civil.GetAlignmentIds().Cast<ObjectId>().Select(id => (Alignment)tr.GetObject(id, OpenMode.ForRead))
                .FirstOrDefault(a => !a.IsReferenceObject && !a.IsReadOnlyReferenceObject && a.Length > 40 &&
                    !((LayerTableRecord)tr.GetObject(a.LayerId, OpenMode.ForRead)).IsLocked && ProfileLabels.Views(tr, a).Count > 0);
            Require(al != null, "Test drawing needs a native alignment longer than 40 drawing units with a profile view.");
            _alignment = al.ObjectId.Handle.ToString();
            _style = _prefix + "_style"; ObjectId style = Civil.Styles.ProfileStyles.Add(_style);
            ObjectId sourceStyle = Civil.Styles.ProfileStyles.Add(_prefix + "_sourceStyle");
            ObjectId empty = Civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Add(_prefix + "_empty");
            var noLabels = (ProfileLabelSetStyle)tr.GetObject(empty, OpenMode.ForWrite);
            while (noLabels.Count > 0) noLabels.RemoveAt(noLabels.Count - 1);
            _labels = _prefix + "_labels"; ObjectId labels = Civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Add(_labels);
            var set = (ProfileLabelSetStyle)tr.GetObject(labels, OpenMode.ForWrite);
            while (set.Count > 0) set.RemoveAt(set.Count - 1);
            var lineStyle = Civil.Styles.LabelStyles.ProfileLabelStyles.LineLabelStyles.Cast<ObjectId>().FirstOrDefault();
            Require(!lineStyle.IsNull, "Test drawing needs a profile line-label style for the nonempty label-set test.");
            set.Add(lineStyle); set[0].DimensionAnchorOption = DimensionAnchorType.GraphViewBottom; set[0].DimensionAnchorValue = 2;
            _layer = _prefix + "_layer";
            var lt = (LayerTable)tr.GetObject(Doc.Database.LayerTableId, OpenMode.ForWrite);
            var layer = new LayerTableRecord { Name = _layer };
            ObjectId layerId = lt.Add(layer); tr.AddNewlyCreatedDBObject(layer, true);
            var sourceLayer = new LayerTableRecord { Name = _prefix + "_sourceLayer" };
            ObjectId sourceLayerId = lt.Add(sourceLayer); tr.AddNewlyCreatedDBObject(sourceLayer, true);
            double start = al.StartingStation + 2, end = al.EndingStation - 2, step = (end - start) / 3;
            ObjectId New(string tail)
            {
                ObjectId id = Autodesk.Civil.DatabaseServices.Profile.CreateByLayout(_prefix + tail, al.ObjectId, sourceLayerId, sourceStyle, empty);
                var p = (Autodesk.Civil.DatabaseServices.Profile)tr.GetObject(id, OpenMode.ForWrite);
                p.PVIs.AddPVI(start, 100); p.PVIs.AddPVI(start + step, 101); p.PVIs.AddPVI(start + 2 * step, 100); p.PVIs.AddPVI(end, 101);
                p.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(p.PVIs[1], Math.Min(10, step / 4));
                return id;
            }
            _a = New("_TOP").Handle.ToString(); _b = New("_B").Handle.ToString(); _c = New("_C").Handle.ToString();
            tr.Commit();
        }
    }

    private static void CheckLayoutCurveCopies()
    {
        foreach (bool withCurves in new[] { false, true })
        {
            string sourceHandle;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                Trail("SEED layout copy case: " + (withCurves ? "symmetric/asymmetric/circular" : "tangents"));
                var al = (Alignment)tr.GetObject(Id(_alignment), OpenMode.ForRead);
                var layers = (LayerTable)tr.GetObject(Doc.Database.LayerTableId, OpenMode.ForRead);
                ObjectId id = Autodesk.Civil.DatabaseServices.Profile.CreateByLayout(_prefix + (withCurves ? "_mixed_curves" : "_tangents"),
                    al.ObjectId, layers[_layer], Civil.Styles.ProfileStyles[_style], Civil.Styles.LabelSetStyles.ProfileLabelSetStyles[_prefix + "_empty"]);
                var p = (Autodesk.Civil.DatabaseServices.Profile)tr.GetObject(id, OpenMode.ForWrite);
                p.Description = "Layout curve reconstruction regression";
                double start = al.StartingStation + 2, step = (al.EndingStation - 2 - start) / 5;
                for (int i = 0; i < 6; i++) p.PVIs.AddPVI(start + i * step, 100 + i % 2);
                if (withCurves)
                {
                    p.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(p.PVIs[1], Math.Min(10, step / 4));
                    p.Entities.AddFreeAsymmetricParabolaByPVIAndLengths(p.PVIs[2], step / 10, step / 5);
                    p.Entities.AddFreeCircularCurveByPVIAndRadius(p.PVIs[3], step * 2);
                }
                sourceHandle = id.Handle.ToString();
                tr.Commit();
            }
            string copyHandle = Run(Settings(ProfileManageAction.Copy, sourceHandle), 1).Items.Single().NewHandle;
            Read(tr =>
            {
                var source = Profile(tr, sourceHandle); var copy = Profile(tr, copyHandle);
                Require(source.PVIs.Count == copy.PVIs.Count && source.Entities.Count == copy.Entities.Count, "Layout regression geometry counts differ.");
                for (int i = 0; i < source.PVIs.Count; i++)
                    Require(Math.Abs(source.PVIs[i].RawStation - copy.PVIs[i].RawStation) < 1e-7 &&
                        Math.Abs(source.PVIs[i].Elevation - copy.PVIs[i].Elevation) < 1e-7 && source.PVIs[i].PVIType == copy.PVIs[i].PVIType,
                        "Layout regression PVI/type differs.");
                var a = source.Entities.OrderBy(e => e.StartStation).ToList(); var b = copy.Entities.OrderBy(e => e.StartStation).ToList();
                if (withCurves)
                    Require(a.OfType<ProfileParabolaSymmetric>().Count() == 1 && a.OfType<ProfileParabolaAsymmetric>().Count() == 1 &&
                        a.OfType<ProfileCircular>().Count() == 1, "Mixed-curve fixture is missing one of the three curve types.");
                else Require(a.All(e => e is ProfileTangent), "Tangent-only fixture contains a curve.");
                for (int i = 0; i < a.Count; i++)
                {
                    Require(a[i].EntityType == b[i].EntityType && Math.Abs(a[i].StartStation - b[i].StartStation) < 1e-7 &&
                        Math.Abs(a[i].EndStation - b[i].EndStation) < 1e-7, "Layout regression curve type/range differs.");
                    if (a[i] is ProfileParabolaSymmetric s)
                        Require(b[i] is ProfileParabolaSymmetric t && Math.Abs(s.Length - t.Length) < 1e-7, "Symmetric parabola length differs.");
                    if (a[i] is ProfileParabolaAsymmetric u)
                        Require(b[i] is ProfileParabolaAsymmetric v && Math.Abs(u.AsymmetricLength1 - v.AsymmetricLength1) < 1e-7 &&
                            Math.Abs(u.AsymmetricLength2 - v.AsymmetricLength2) < 1e-7, "Asymmetric parabola lengths differ.");
                    if (a[i] is ProfileCircular c)
                        Require(b[i] is ProfileCircular d && Math.Abs(c.Radius - d.Radius) < 1e-7, "Circular radius differs.");
                    for (int j = 0; j <= 4; j++)
                    {
                        double station = a[i].StartStation + (a[i].EndStation - a[i].StartStation) * j / 4;
                        Require(Math.Abs(source.ElevationAt(station) - copy.ElevationAt(station)) < 1e-7, "Layout regression elevation differs for " + a[i].EntityType);
                    }
                }
                return true;
            });
            Log("PROFILE-MGR-LAYOUT-COPY-CHECKED: " + (withCurves ? "symmetric parabola, asymmetric parabola, circular" : "tangent-only"));
            Run(Settings(ProfileManageAction.Delete, copyHandle, sourceHandle), 2);
        }
    }

    private static void CheckLockedLayer()
    {
        using (Doc.LockDocument())
        using (var tr = Doc.Database.TransactionManager.StartTransaction())
        {
            var p = Profile(tr, _b); ((LayerTableRecord)tr.GetObject(p.LayerId, OpenMode.ForWrite)).IsLocked = true; tr.Commit();
        }
        try
        {
            var s = Settings(ProfileManageAction.Edit); s.Edits.Add(new() { Handle = _b, Description = "must not apply" });
            var refused = Run(s, 0);
            Require(refused.Items.Single().Message.Contains("Locked", StringComparison.OrdinalIgnoreCase), "Locked layer refusal absent.");
        }
        finally
        {
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            { ((LayerTableRecord)tr.GetObject(Profile(tr, _b).LayerId, OpenMode.ForWrite)).IsLocked = false; tr.Commit(); }
        }
    }

    [CommandMethod("C3DPROPROFILEMGRUNDO1", CommandFlags.Modal)]
    public void Undo1() => Guard(() =>
    {
        Require(_corePassed && !_failed, "Core fixture did not pass; undo test cannot start.");
        _beforeUndoA = Description(_a); _beforeUndoB = Description(_b);
        var s = Settings(ProfileManageAction.Edit); s.Edits.Add(new() { Handle = _a, Description = "PM undo run one" }); Run(s, 1);
        Require(Description(_a) == "PM undo run one", "Undo1 did not apply.");
    });

    [CommandMethod("C3DPROPROFILEMGRUNDO2", CommandFlags.Modal)]
    public void Undo2() => Guard(() =>
    {
        Require(_corePassed && !_failed, "Prior fixture step did not pass.");
        var s = Settings(ProfileManageAction.Edit); s.Edits.Add(new() { Handle = _b, Description = "PM undo run two" }); Run(s, 1);
        Require(Description(_b) == "PM undo run two", "Undo2 did not apply.");
    });

    [CommandMethod("C3DPROPROFILEMGRVERIFYUNDO2", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
    public void VerifyUndo2() => Guard(() =>
    {
        Require(_corePassed && !_failed, "Prior fixture step did not pass.");
        Require(Description(_b) == _beforeUndoB && Description(_a) == "PM undo run one", "One U did not undo only the second run.");
        _undo2Passed = true;
    });

    [CommandMethod("C3DPROPROFILEMGRVERIFYUNDO1", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
    public void VerifyUndo1() => Guard(() =>
    {
        Require(_corePassed && _undo2Passed && !_failed, "Prior fixture steps did not pass.");
        Require(Description(_a) == _beforeUndoA && Description(_b) == _beforeUndoB, "Second U did not restore the first run.");
        Log("PROFILE-MGR-PASS");
    });
}
