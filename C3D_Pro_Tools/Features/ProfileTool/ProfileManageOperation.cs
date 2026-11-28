using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ProfileManagerFixture")]

namespace C3DProTools.ProfileTool
{
    public static partial class ProfileOperations
    {
        /// <summary>Headless preview/apply. Expected validation failures skip items. A host mutation/commit failure aborts
        /// the entire run, including earlier items and temporary names. Success is reported only after Commit.</summary>
        public static ProfileManageResult Manage(Document doc, ProfileManageSettings settings, bool apply = true)
        {
            var result = new ProfileManageResult();
            if (settings == null || string.IsNullOrWhiteSpace(settings.Drawing) ||
                !string.Equals(settings.Drawing, doc.Name, StringComparison.OrdinalIgnoreCase))
            {
                result.Items.Add(new() { Status = "Rejected", Message = "Settings must name the current drawing exactly." });
                return result;
            }
            ProfileManageItemResult current = null;
            try
            {
                using (doc.LockDocument())
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var civil = CivilDocument.GetCivilDocument(doc.Database);
                    var scan = ProfileScanner.Scan(doc.Database, civil, tr);
                    if (settings.Action == ProfileManageAction.CreateSurface)
                        return ManageCreate(doc, civil, tr, scan, settings, apply, result);

                    var wanted = (settings.Action == ProfileManageAction.Edit ? settings.Edits.Select(e => e.Handle) : settings.Handles)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var byHandle = scan.Rows.ToDictionary(r => r.Handle, StringComparer.OrdinalIgnoreCase);
                    var targets = new List<ProfileRow>();
                    foreach (string handle in wanted)
                    {
                        if (!byHandle.TryGetValue(handle, out var row))
                        { result.Items.Add(new() { Handle = handle, Status = "Skipped", Message = "Not a live profile in this drawing." }); continue; }
                        targets.Add(row);
                        result.Items.Add(new() { Handle = row.Handle, Alignment = row.Alignment, Profile = row.Profile,
                            Status = row.ReadOnlyReason.Length > 0 ? "Skipped" : "Planned", Message = row.ReadOnlyReason,
                            Uses = settings.Action == ProfileManageAction.Delete ? row.Uses.ToList() : new() });
                    }
                    var edits = settings.Edits.GroupBy(e => e.Handle, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
                    var desired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (settings.Action == ProfileManageAction.Rename)
                        foreach (var row in targets) desired[row.Handle] = ProfileManageRules.Rename(row.NameInfo(), settings.Rename);
                    else if (settings.Action == ProfileManageAction.Edit)
                        foreach (var row in targets) if (edits[row.Handle].Name != null) desired[row.Handle] = edits[row.Handle].Name;
                    var names = ProfileManageRules.Plan(scan.Rows.Select(r => r.NameInfo()).ToList(), desired);
                    foreach (var plan in names)
                    {
                        var item = result.Items.Single(i => i.Handle.Equals(plan.Source.Handle, StringComparison.OrdinalIgnoreCase));
                        item.NewName = plan.Name;
                        if (plan.Error.Length > 0) { item.Status = "Skipped"; item.Message = plan.Error; }
                        else if (plan.Name != plan.Source.Name)
                        {
                            try { SymbolUtilityServices.ValidateSymbolName(plan.Name, false); }
                            catch (Exception ex) { item.Status = "Skipped"; item.Message = "Invalid Civil name: " + ex.Message; }
                            item.Warnings.Add("Profile View Tools / Match bands, Pro Run and TOP Fit/PVMGR use profile names to choose roles. " +
                                "Review TOP/TOD, the saved TOP pattern and proposed-profile words before renaming; those tools' settings are unchanged.");
                            var roleRules = ProfileViewToolsSettings.Load().Rules;
                            if (ProfileViewMatch.IsTopName(plan.Source.Name, roleRules) && !ProfileViewMatch.IsTopName(plan.Name, roleRules))
                                item.Warnings.Add("This name loses the TOP role used by Profile View Tools, Match bands and sheets (saved words: " +
                                    string.Join(", ", roleRules.TopWords) + "). Later Match can hide it or create a replacement TOP.");
                            if (plan.Source.Name.Contains("TOP", StringComparison.OrdinalIgnoreCase) && !plan.Name.Contains("TOP", StringComparison.OrdinalIgnoreCase))
                                item.Warnings.Add("TOP Fit/PVMGR with its default TOP search will no longer find this profile. Update that search before fitting or creating missing TOPs.");
                        }
                    }
                    ObjectId style = settings.Style == null ? ObjectId.Null : FindStyle(tr, civil.Styles.ProfileStyles.Cast<ObjectId>(), settings.Style);
                    ObjectId labels = settings.LabelSet == null ? ObjectId.Null : FindStyle(tr, civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>(), settings.LabelSet);
                    ObjectId layer = settings.Layer == null ? ObjectId.Null : FindLayer(tr, doc.Database, settings.Layer);
                    var definitions = labels.IsNull ? null : ProfileLabels.FromSet((ProfileLabelSetStyle)tr.GetObject(labels, OpenMode.ForRead));
                    var copyLabels = new Dictionary<string, Dictionary<ObjectId, List<ProfileLabels.Definition>>>();
                    var taken = scan.Rows.GroupBy(r => r.AlignmentId).ToDictionary(g => g.Key,
                        g => g.Select(r => r.Profile).ToHashSet(StringComparer.OrdinalIgnoreCase));
                    ObjectId emptySet = civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>()
                        .FirstOrDefault(id => ((ProfileLabelSetStyle)tr.GetObject(id, OpenMode.ForRead)).Count == 0);

                    foreach (var row in targets)
                    {
                        current = result.Items.Single(i => i.Handle.Equals(row.Handle, StringComparison.OrdinalIgnoreCase));
                        if (current.Status != "Planned") continue;
                        var p = (Profile)tr.GetObject(row.ProfileId, OpenMode.ForRead);
                        var al = (Alignment)tr.GetObject(row.AlignmentId, OpenMode.ForRead);
                        try
                        {
                            if (settings.Action == ProfileManageAction.Copy)
                            {
                                if (p.ProfileType != ProfileType.FG && p.ProfileType != ProfileType.EG)
                                    throw new InvalidOperationException($"{p.ProfileType} cannot be copied faithfully with the verified API; its source/dependency would change.");
                                if (ProfileRead.Required(ProfileRead.EntityCount(p), "entity count") == 0)
                                    throw new InvalidOperationException("Empty profile has no geometry to copy faithfully.");
                                ProfileRead.Required(ProfileRead.PviCount(p), "PVIs");
                                ProfileRead.Required(ProfileRead.StartingStation(p), "starting station");
                                ProfileRead.Required(ProfileRead.EndingStation(p), "ending station");
                                if (p.ProfileType == ProfileType.FG &&
                                    ProfileRead.Required(ProfileRead.HasDesignDependencies(p), "design-criteria settings"))
                                    throw new InvalidOperationException("Layout copy would lose dynamic/design-criteria settings; copy refused.");
                                if (p.ProfileType == ProfileType.EG)
                                {
                                    ObjectId source = ProfileRead.DataSourceId(p);
                                    if (source.IsNull || source.IsErased)
                                        throw new InvalidOperationException("Surface source is missing; geometry/name matching is insufficient for a faithful copy.");
                                    ProfileRead.Required(ProfileRead.Offset(p), "surface offset");
                                    ProfileRead.Required(ProfileRead.UpdateMode(p), "update mode");
                                }
                                if (emptySet.IsNull) throw new InvalidOperationException("Copy needs an empty profile label set in this drawing to preserve view-specific labels.");
                                current.NewName = ProfileManageRules.CopyName(row.Profile, taken[row.AlignmentId]);
                                string error = ProfileManageRules.NameError(current.NewName);
                                if (error.Length > 0) throw new InvalidOperationException(error);
                                SymbolUtilityServices.ValidateSymbolName(current.NewName, false);
                                var perView = new Dictionary<ObjectId, List<ProfileLabels.Definition>>();
                                foreach (var view in ProfileLabels.Views(tr, al))
                                {
                                    CheckLabelsWritable(tr, view, p.ObjectId);
                                    perView[view.ObjectId] = ProfileLabels.Read(tr, view, p.ObjectId);
                                }
                                copyLabels[row.Handle] = perView;
                                current.Message = "Same alignment, geometry, style, layer, description and label definitions in each view.";
                            }
                            else if (definitions != null)
                            {
                                var views = ProfileLabels.Views(tr, al);
                                if (views.Count == 0) throw new InvalidOperationException("No profile views: label sets are applied to labels in views. Create a view first.");
                                foreach (var view in views) CheckLabelsWritable(tr, view, p.ObjectId);
                                current.Message = "Reapply label set in every view of this alignment; existing profile label groups are replaced.";
                            }
                            else if (settings.Action == ProfileManageAction.Delete)
                            {
                                foreach (var view in ProfileLabels.Views(tr, al)) CheckLabelsWritable(tr, view, p.ObjectId);
                            }
                            if (settings.Action is ProfileManageAction.Edit or ProfileManageAction.Rename &&
                                (!desired.TryGetValue(row.Handle, out string name) || name == row.Profile) &&
                                (!edits.TryGetValue(row.Handle, out var edit) || edit.Description == null || edit.Description == row.Description) &&
                                style.IsNull && layer.IsNull && definitions == null)
                            { current.Status = "Unchanged"; current.Message = "No changes requested."; }
                            if (current.Status == "Planned" && settings.Action is ProfileManageAction.Edit or ProfileManageAction.Rename)
                            {
                                var changes = new List<string>();
                                if (desired.TryGetValue(row.Handle, out var newName) && newName != row.Profile) changes.Add("Name: " + row.Profile + " -> " + newName);
                                if (edits.TryGetValue(row.Handle, out var change) && change.Description != null)
                                    changes.Add("Description: " + row.Description + " -> " + change.Description);
                                if (settings.Style != null) changes.Add("Style: " + row.Style + " -> " + settings.Style);
                                if (settings.Layer != null) changes.Add("Layer: " + row.Layer + " -> " + settings.Layer);
                                if (settings.LabelSet != null) changes.Add("Label set: " + row.LabelSet + " -> " + settings.LabelSet + " (replace groups in all alignment views)");
                                current.Message = string.Join("; ", changes);
                            }
                        }
                        catch (Exception ex) { current.Status = "Skipped"; current.Message = ex.Message; }
                    }

                    // A skipped profile keeps its old name. Replan after ALL validation (including label/view checks), so
                    // nobody can depend on a name being vacated by an item that will actually stay untouched.
                    RecheckNames(scan, result, desired);
                    if (!apply) { tr.Commit(); return result; }
                    if (!settings.AcceptNameWarnings)
                        foreach (var item in result.Items.Where(i => i.Status == "Planned" && i.Warnings.Count > 0))
                        { item.Status = "Skipped"; item.Message = "Name-rule warning must be acknowledged in the preview before applying."; }
                    RecheckNames(scan, result, desired);
                    var active = result.Items.Where(i => i.Status == "Planned").ToList();
                    if (active.Count == 0) { tr.Commit(); return result; }
                    // Two-phase rename permits swaps/cycles without exposing intermediate names on failure.
                    foreach (var item in active.Where(i => desired.ContainsKey(i.Handle) && i.NewName != i.Profile))
                    {
                        current = item;
                        ((Profile)tr.GetObject(byHandle[item.Handle].ProfileId, OpenMode.ForWrite)).Name = "C3DPRO_TMP_" + Guid.NewGuid().ToString("N");
                    }
                    foreach (var item in active)
                    {
                        current = item;
                        var row = byHandle[item.Handle];
                        var p = (Profile)tr.GetObject(row.ProfileId, OpenMode.ForWrite);
                        var al = (Alignment)tr.GetObject(row.AlignmentId, OpenMode.ForRead);
                        switch (settings.Action)
                        {
                            case ProfileManageAction.Delete:
                                p.Erase();
                                if (!p.IsErased) throw new InvalidOperationException("Civil 3D did not erase the profile.");
                                item.Message = "Profile deleted; its alignment is retained.";
                                break;
                            case ProfileManageAction.Copy:
                                ObjectId id = p.ProfileType == ProfileType.FG
                                    ? ProfileLayoutCopy.Create(tr, p, item.NewName, emptySet)
                                    : Profile.CreateFromSurface(item.NewName, al.ObjectId, ProfileRead.DataSourceId(p), p.LayerId, p.StyleId, emptySet,
                                        ProfileRead.Required(ProfileRead.Offset(p), "surface offset"),
                                        // Surface profiles can end a hair past the alignment; Civil 3D refuses to sample there.
                                        Math.Max(al.StartingStation, ProfileRead.Required(ProfileRead.StartingStation(p), "starting station")),
                                        Math.Min(al.EndingStation, ProfileRead.Required(ProfileRead.EndingStation(p), "ending station")));
                                var copy = (Profile)tr.GetObject(id, OpenMode.ForWrite);
                                copy.Description = p.Description; copy.Plinegen = p.Plinegen;
                                if (p.ProfileType == ProfileType.EG) copy.UpdateMode = ProfileRead.Required(ProfileRead.UpdateMode(p), "update mode");
                                VerifyCopy(p, copy);
                                foreach (var view in ProfileLabels.Views(tr, al))
                                {
                                    var expected = copyLabels[row.Handle][view.ObjectId];
                                    ProfileLabels.Replace(tr, view, id, expected);
                                    var sourceOverride = view.GraphOverrides.Cast<ProfileOverride>().FirstOrDefault(o => o.ProfileId == p.ObjectId);
                                    var copyOverride = view.GraphOverrides.Cast<ProfileOverride>().Single(o => o.ProfileId == id);
                                    copyOverride.Draw = sourceOverride?.Draw ?? false;
                                    copyOverride.UseOverrideStyle = sourceOverride?.UseOverrideStyle ?? false;
                                    if (copyOverride.UseOverrideStyle) copyOverride.OverrideStyleId = sourceOverride.OverrideStyleId;
                                    if (copyOverride.Draw != (sourceOverride?.Draw ?? false) ||
                                        copyOverride.UseOverrideStyle != (sourceOverride?.UseOverrideStyle ?? false) ||
                                        (copyOverride.UseOverrideStyle && copyOverride.OverrideStyleId != sourceOverride.OverrideStyleId))
                                        throw new InvalidOperationException("Copied profile view visibility/style override differs in " + view.Name + ".");
                                    if (!ProfileLabels.Equivalent(ProfileLabels.Read(tr, view, id), expected, true))
                                        throw new InvalidOperationException("Copied profile label definitions differ in " + view.Name + ".");
                                }
                                item.NewHandle = id.Handle.ToString();
                                break;
                            default:
                                if (desired.ContainsKey(item.Handle)) p.Name = item.NewName;
                                if (edits.TryGetValue(item.Handle, out var edit) && edit.Description != null) p.Description = edit.Description;
                                if (!style.IsNull) p.StyleId = style;
                                if (!layer.IsNull) p.LayerId = layer;
                                if (definitions != null)
                                    foreach (var view in ProfileLabels.Views(tr, al))
                                    {
                                        ProfileLabels.Replace(tr, view, p.ObjectId, definitions);
                                        if (!ProfileLabels.Equivalent(ProfileLabels.Read(tr, view, p.ObjectId), definitions))
                                            throw new InvalidOperationException("Label definitions differ after applying in " + view.Name + ".");
                                    }
                                if ((desired.ContainsKey(item.Handle) && p.Name != item.NewName) ||
                                    (edit?.Description != null && p.Description != edit.Description) ||
                                    (!style.IsNull && p.StyleId != style) || (!layer.IsNull && p.LayerId != layer))
                                    throw new InvalidOperationException("Civil 3D did not retain the requested properties.");
                                break;
                        }
                    }
                    tr.Commit();
                    foreach (var item in active) item.Status = "Done";
                    result.Committed = true;
                }
            }
            catch (Exception ex)
            {
                foreach (var item in result.Items.Where(i => i.Status == "Planned"))
                { item.Status = "Rolled back"; item.NewHandle = ""; item.Message = "Run rolled back: " + ex.Message; }
                if (result.Items.Count == 0) result.Items.Add(new() { Status = "Rejected", Message = ex.Message });
            }
            return result;
        }


        private static void RecheckNames(ScanResult scan, ProfileManageResult result, Dictionary<string, string> desired)
        {
            var permitted = result.Items.Where(i => i.Status == "Planned" && desired.ContainsKey(i.Handle))
                .ToDictionary(i => i.Handle, i => desired[i.Handle], StringComparer.OrdinalIgnoreCase);
            foreach (var p in ProfileManageRules.Plan(scan.Rows.Select(r => r.NameInfo()).ToList(), permitted).Where(p => p.Error.Length > 0))
            {
                var item = result.Items.Single(i => i.Handle.Equals(p.Source.Handle, StringComparison.OrdinalIgnoreCase));
                item.Status = "Skipped"; item.Message = p.Error;
            }
        }

        private static ObjectId FindStyle(Transaction tr, IEnumerable<ObjectId> ids, string name) => ids
            .FirstOrDefault(id => string.Equals(((StyleBase)tr.GetObject(id, OpenMode.ForRead)).Name, name, StringComparison.OrdinalIgnoreCase))
            is var found && !found.IsNull ? found : throw new InvalidOperationException("Style / label set not found: " + name);

        private static ObjectId FindLayer(Transaction tr, Database db, string name)
        {
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!layers.Has(name)) throw new InvalidOperationException("Layer not found: " + name);
            var layer = (LayerTableRecord)tr.GetObject(layers[name], OpenMode.ForRead);
            if (layer.IsLocked || layer.IsDependent) throw new InvalidOperationException("Target layer is locked or xref-dependent: " + name);
            return layer.ObjectId;
        }

        private static void CheckLabelsWritable(Transaction tr, ProfileView view, ObjectId profile)
        {
            if (view.IsReferenceObject || view.IsReadOnlyReferenceObject) throw new InvalidOperationException("Profile view is a reference: " + view.Name);
            foreach (ObjectId id in ProfileLabels.Groups(view, profile).Append(view.ObjectId))
            {
                var e = (Autodesk.AutoCAD.DatabaseServices.Entity)tr.GetObject(id, OpenMode.ForRead);
                var layer = (LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead);
                if (layer.IsLocked || layer.IsDependent) throw new InvalidOperationException("Labels / view on locked or xref layer: " + layer.Name);
            }
        }

        private static void VerifyCopy(Profile source, Profile copy)
        {
            double sourceStart = ProfileRead.Required(ProfileRead.StartingStation(source), "starting station");
            double sourceEnd = ProfileRead.Required(ProfileRead.EndingStation(source), "ending station");
            double copyStart = ProfileRead.Required(ProfileRead.StartingStation(copy), "starting station");
            double copyEnd = ProfileRead.Required(ProfileRead.EndingStation(copy), "ending station");
            if (source.ProfileType == ProfileType.EG)
            {
                ObjectId sourceId = ProfileRead.DataSourceId(source), copyId = ProfileRead.DataSourceId(copy);
                if (sourceId.IsNull || copyId.IsNull || sourceId != copyId ||
                    ProfileRead.Required(ProfileRead.UpdateMode(source), "update mode") != ProfileRead.Required(ProfileRead.UpdateMode(copy), "update mode") ||
                    Math.Abs(ProfileRead.Required(ProfileRead.Offset(copy), "surface offset") -
                        ProfileRead.Required(ProfileRead.Offset(source), "surface offset")) > 1e-7)
                    throw new InvalidOperationException("Copy surface source/offset differs or is unavailable; entire run rolled back.");
            }
            if (copy.AlignmentId != source.AlignmentId || copy.ProfileType != source.ProfileType || copy.StyleId != source.StyleId ||
                copy.LayerId != source.LayerId || copy.Description != source.Description ||
                ProfileRead.Required(ProfileRead.EntityCount(copy), "entity count") != ProfileRead.Required(ProfileRead.EntityCount(source), "entity count") ||
                ProfileRead.Required(ProfileRead.PviCount(copy), "PVIs") != ProfileRead.Required(ProfileRead.PviCount(source), "PVIs") ||
                Math.Abs(copyStart - sourceStart) > 1e-7 || Math.Abs(copyEnd - sourceEnd) > 1e-7)
                throw new InvalidOperationException("Copy differs from source; cannot reproduce geometry/PVI counts/range for " +
                    string.Join(", ", source.Entities.Select(e => e.EntityType).Distinct()) + "; entire run rolled back.");
            for (int i = 0; i < source.PVIs.Count; i++)
                if (Math.Abs(source.PVIs[i].RawStation - copy.PVIs[i].RawStation) > 1e-7 || Math.Abs(source.PVIs[i].Elevation - copy.PVIs[i].Elevation) > 1e-7 ||
                    (source.ProfileType == ProfileType.FG && source.PVIs[i].PVIType != copy.PVIs[i].PVIType))
                    throw new InvalidOperationException($"Copy PVI {i} differs ({source.ProfileType}); entire run rolled back.");
            // Entity boundaries plus interior checks distinguish curves from chords and detect stale EG samples.
            var a = source.Entities.OrderBy(e => e.StartStation).ToList();
            var b = copy.Entities.OrderBy(e => e.StartStation).ToList();
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].EntityType != b[i].EntityType || Math.Abs(a[i].StartStation - b[i].StartStation) > 1e-7 ||
                    Math.Abs(a[i].EndStation - b[i].EndStation) > 1e-7 || Math.Abs(a[i].StartElevation - b[i].StartElevation) > 1e-7 ||
                    Math.Abs(a[i].EndElevation - b[i].EndElevation) > 1e-7)
                    throw new InvalidOperationException($"Copy entity {i} ({a[i].EntityType}) geometry/type differs; cannot faithfully reproduce that curve; entire run rolled back.");
                if (source.ProfileType == ProfileType.FG) ProfileLayoutCopy.VerifyParameters(a[i], b[i]);
                for (int j = 1; j < 4; j++)
                {
                    double st = a[i].StartStation + (a[i].EndStation - a[i].StartStation) * j / 4.0;
                    if (Math.Abs(source.ElevationAt(st) - copy.ElevationAt(st)) > 1e-7)
                        throw new InvalidOperationException($"Copy {a[i].EntityType} elevations differ at station {st:G17}; entire run rolled back.");
                }
            }
        }

        private static ProfileManageResult ManageCreate(Document doc, CivilDocument civil, Transaction tr, ScanResult scan, ProfileManageSettings s,
            bool apply, ProfileManageResult result)
        {
            ObjectId surface = scan.Surfaces.FirstOrDefault(x => x.Name.Equals(s.Surface, StringComparison.OrdinalIgnoreCase))?.Id ?? ObjectId.Null;
            if (surface.IsNull) throw new InvalidOperationException("Surface not found: " + s.Surface);
            ObjectId style = FindStyle(tr, civil.Styles.ProfileStyles.Cast<ObjectId>(), s.Style ?? "");
            ObjectId labels = FindStyle(tr, civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>(), s.LabelSet ?? "");
            ObjectId layer = s.Layer == null ? doc.Database.Clayer : FindLayer(tr, doc.Database, s.Layer);
            // Validate even the current-layer default before creating anything.
            FindLayer(tr, doc.Database, ((LayerTableRecord)tr.GetObject(layer, OpenMode.ForRead)).Name);
            var work = new List<(ObjectId alignment, string name, ProfileManageItemResult item)>();
            foreach (ObjectId id in scan.AlignmentIds)
            {
                var al = (Alignment)tr.GetObject(id, OpenMode.ForRead);
                var item = new ProfileManageItemResult { Handle = id.Handle.ToString(), Alignment = al.Name };
                result.Items.Add(item);
                if (al.IsReferenceObject || al.IsReadOnlyReferenceObject || ((LayerTableRecord)tr.GetObject(al.LayerId, OpenMode.ForRead)).IsLocked)
                { item.Status = "Skipped"; item.Message = "Alignment is a reference or on a locked layer."; continue; }
                if (s.SkipExisting && scan.Rows.Any(r => r.AlignmentId == id && r.IsFrom(s.Surface, true)))
                { item.Status = "Skipped"; item.Message = "A profile from this surface already exists."; continue; }
                var taken = scan.Rows.Where(r => r.AlignmentId == id).Select(r => r.Profile).ToHashSet(StringComparer.OrdinalIgnoreCase);
                string name = UniqueName(ProfileManageRules.Expand(s.CreatePattern, new() { Alignment = al.Name, Surface = s.Surface, Type = "EG" }), taken);
                string error = ProfileManageRules.NameError(name);
                if (error.Length == 0 && (name.Contains('{') || name.Contains('}'))) error = "Unknown name token.";
                if (error.Length > 0) { item.Status = "Skipped"; item.Message = error; continue; }
                SymbolUtilityServices.ValidateSymbolName(name, false);
                item.NewName = name;
                work.Add((id, name, item));
            }
            if (!apply || work.Count == 0) return result;
            try
            {
                foreach (var w in work)
                {
                    ObjectId id = Profile.CreateFromSurface(w.name, w.alignment, surface, layer, style, labels);
                    var p = (Profile)tr.GetObject(id, OpenMode.ForWrite);
                    if (p.Entities.Count == 0)
                    { p.Erase(); w.item.Status = "Skipped"; w.item.Message = "Surface does not cover the alignment; empty profile removed."; }
                    else w.item.NewHandle = id.Handle.ToString();
                }
                tr.Commit();
                result.Committed = true;
                foreach (var item in work.Select(w => w.item).Where(i => i.Status == "Planned")) item.Status = "Done";
            }
            catch (Exception ex)
            {
                tr.Abort();
                foreach (var item in work.Select(w => w.item))
                { item.Status = "Rolled back"; item.NewHandle = ""; item.Message = ex.Message; }
            }
            return result;
        }
    }
}
