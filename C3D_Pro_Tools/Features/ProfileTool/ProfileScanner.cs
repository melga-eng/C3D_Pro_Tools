using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;
using CivilSurface = Autodesk.Civil.DatabaseServices.Surface;

namespace C3DProTools.ProfileTool
{
    /// <summary>One profile found on one alignment.</summary>
    public sealed class ProfileRow
    {
        public ObjectId ProfileId;
        public ObjectId AlignmentId;
        public string Alignment;
        public string Profile;
        public ProfileType Type;
        public string Handle => ProfileId.Handle.ToString();
        public string Description = "", Style = "", LabelSet = "", Layer = "", Views = "", ReadOnlyReason = "";
        public bool IsReference;
        public double? Start, End;
        internal ObjectId SourceSurfaceId;
        internal double? Offset;
        internal ProfileUpdateType? UpdateMode;
        internal string MetadataNote = "";
        internal List<(ProfileEntityType type, double s0, double z0, double s1, double z1)> Segments = new();
        public List<string> Uses = new();
        public string Stations => Start.HasValue && End.HasValue ? $"{Start:0.###} - {End:0.###}" : "(empty / unavailable)";
        public ProfileNameInfo NameInfo() => new() { Handle = Handle, AlignmentKey = AlignmentId.Handle.ToString(),
            Alignment = Alignment, Name = Profile, Type = Type.ToString(), Surface = Surface, ReadOnlyReason = ReadOnlyReason };
        /// <summary>Resolved source surface name; empty when not a surface profile or no match.</summary>
        public string Surface = "";
        /// <summary>How the surface was found: geometry, geometry + name, name only, ambiguous, none.</summary>
        public string Match = "";
        /// <summary>Every surface the profile's elevations agree with (more than one when surfaces overlap, e.g. pasted).</summary>
        public List<string> Candidates = new();
        /// <summary>Surface profile with no data (surface does not cover the alignment).</summary>
        public bool IsEmpty;
        /// <summary>Another profile on the same alignment already comes from the same surface.</summary>
        public bool IsDuplicate;
        public string Note => string.Join("; ", new[] { IsEmpty ? "empty" : IsDuplicate ? "duplicate" : "", MetadataNote }.Where(s => s.Length > 0));
        public bool IsAmbiguous => Match == MatchAmbiguous;
        public bool IsSurfaceProfile => Type == ProfileType.EG;

        public const string MatchAmbiguous = "ambiguous";

        /// <summary>True if this profile comes from the named surface, or could (ambiguous) when includeAmbiguous.</summary>
        public bool IsFrom(string surface, bool includeAmbiguous)
        {
            if (string.Equals(Surface, surface, StringComparison.OrdinalIgnoreCase)) return true;
            return includeAmbiguous && IsAmbiguous && Candidates.Contains(surface, StringComparer.OrdinalIgnoreCase);
        }
    }

    public sealed class SurfaceInfo
    {
        public ObjectId Id;
        public string Name;
    }

    public sealed class ScanResult
    {
        public List<ProfileRow> Rows = new();
        public List<SurfaceInfo> Surfaces = new();
        public List<ObjectId> AlignmentIds = new();
    }

    internal sealed class ProfileDrawingChoices
    {
        public List<string> Styles = new(), LabelSets = new(), Layers = new();
        public string DefaultStyle = "", EmptyLabelSet = "", CurrentLayer = "";
    }

    /// <summary>
    /// Reads every alignment's profiles. Civil 3D 2026 supplies DataSourceId; geometry/name matching is a fallback
    /// for older or broken surface links. Fallback matches are displayed explicitly, never used to copy a surface profile.
    /// </summary>
    public static class ProfileScanner
    {
        private const int Samples = 15;
        private const double Tolerance = 0.01;   // drawing units (m)
        private const int MinHits = 3;

        internal static ProfileDrawingChoices Choices(Database db, CivilDocument civil)
        {
            using var tr = db.TransactionManager.StartTransaction();
            var result = new ProfileDrawingChoices
            {
                Styles = civil.Styles.ProfileStyles.Cast<ObjectId>().Select(id => StyleName(tr, id)).OrderBy(n => n).ToList(),
                LabelSets = civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>().Select(id => StyleName(tr, id)).OrderBy(n => n).ToList(),
                CurrentLayer = ((LayerTableRecord)tr.GetObject(db.Clayer, OpenMode.ForRead)).Name,
                EmptyLabelSet = civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>()
                    .Select(id => (ProfileLabelSetStyle)tr.GetObject(id, OpenMode.ForRead)).FirstOrDefault(s => s.Count == 0)?.Name ?? "",
            };
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            result.Layers = lt.Cast<ObjectId>().Select(id => (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead))
                .Where(l => !l.IsDependent && !l.IsLocked).Select(l => l.Name).OrderBy(n => n).ToList();
            // Retain the old create default: most-used EG style, otherwise a style containing Existing.
            var usual = civil.GetAlignmentIds().Cast<ObjectId>().Select(id => (Alignment)tr.GetObject(id, OpenMode.ForRead))
                .SelectMany(al => al.GetProfileIds().Cast<ObjectId>()).Select(id => (Profile)tr.GetObject(id, OpenMode.ForRead))
                .Where(p => p.ProfileType == ProfileType.EG).GroupBy(p => p.StyleName).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            result.DefaultStyle = usual ?? result.Styles.FirstOrDefault(n => n.Contains("Existing", StringComparison.OrdinalIgnoreCase)) ?? result.Styles.FirstOrDefault() ?? "";
            return result;
        }

        public static ScanResult Scan(Database db, CivilDocument civil, Transaction existing = null)
        {
            var result = new ScanResult();
            using (var owned = existing == null ? db.TransactionManager.StartTransaction() : null)
            {
                var tr = existing ?? owned;
                var surfaces = new List<CivilSurface>();
                var labelSets = civil.Styles.LabelSetStyles.ProfileLabelSetStyles.Cast<ObjectId>()
                    .Select(id => (ProfileLabelSetStyle)tr.GetObject(id, OpenMode.ForRead)).ToList();
                foreach (ObjectId sid in civil.GetSurfaceIds())
                {
                    if (tr.GetObject(sid, OpenMode.ForRead) is CivilSurface s)
                    {
                        surfaces.Add(s);
                        result.Surfaces.Add(new SurfaceInfo { Id = sid, Name = s.Name });
                    }
                }
                result.Surfaces.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

                foreach (ObjectId aid in civil.GetAlignmentIds())
                {
                    if (tr.GetObject(aid, OpenMode.ForRead) is not Alignment al) continue;
                    result.AlignmentIds.Add(aid);
                    foreach (ObjectId pid in al.GetProfileIds())
                    {
                        if (tr.GetObject(pid, OpenMode.ForRead) is not Profile p) continue;
                        var row = new ProfileRow
                        {
                            ProfileId = pid,
                            AlignmentId = aid,
                            Alignment = al.Name,
                            Profile = p.Name,
                            Type = p.ProfileType,
                            Description = p.Description,
                            Style = p.StyleName,
                            Layer = p.Layer,
                            IsReference = p.IsReferenceObject || p.IsReadOnlyReferenceObject || p.IsReferenceSubObject,
                            ReadOnlyReason = ReadOnlyReason(tr, p, al),
                            LabelSet = ProfileLabels.Display(tr, al, p, labelSets),
                        };
                        row.Start = ProfileRead.StartingStation(p); row.End = ProfileRead.EndingStation(p);
                        row.Views = string.Join(", ", ProfileLabels.Views(tr, al).Where(v => v.GraphOverrides.Cast<ProfileOverride>()
                            .Any(o => o.ProfileId == pid && o.Draw) && (!row.Start.HasValue || !row.End.HasValue ||
                            v.StationEnd >= row.Start && v.StationStart <= row.End)).Select(v => v.Name));
                        if (p.ProfileType == ProfileType.EG)
                        {
                            int? count = ProfileRead.EntityCount(p);
                            row.IsEmpty = count == 0;
                            row.Offset = ProfileRead.Offset(p); row.UpdateMode = ProfileRead.UpdateMode(p);
                            row.Segments = ProfileRead.SurfaceSegments(p);
                            if (!count.HasValue || !row.Offset.HasValue || !row.UpdateMode.HasValue || row.Segments == null)
                                row.MetadataNote = "surface metadata unavailable; not auto-checked as a duplicate";
                            ObjectId source = ProfileRead.DataSourceId(p);
                            if (!source.IsNull && !source.IsErased && tr.GetObject(source, OpenMode.ForRead) is CivilSurface actual)
                            {
                                row.Surface = actual.Name;
                                row.Match = "source ID";
                                row.SourceSurfaceId = source;
                                row.Candidates.Add(actual.Name);
                            }
                            else if (row.IsEmpty)
                            {
                                // Nothing to sample; the name is all there is.
                                row.Surface = LongestNameIn(row.Profile, surfaces.Select(s => s.Name)) ?? "";
                                row.Match = row.Surface == "" ? "none" : "name only";
                            }
                            else if (count.HasValue)
                            {
                                ResolveSurface(row, al, p, surfaces);
                            }
                            else row.Match = "none";
                        }
                        result.Rows.Add(row);
                    }
                }
                // Read dependencies across every alignment, including superimposed profiles on another alignment.
                var byId = result.Rows.ToDictionary(r => r.ProfileId);
                foreach (var row in result.Rows)
                {
                    var p = (Profile)tr.GetObject(row.ProfileId, OpenMode.ForRead);
                    ObjectId source = row.Type == ProfileType.Superimposed ? ProfileRead.DataSourceId(p) : ObjectId.Null;
                    if (row.Type == ProfileType.Superimposed && byId.TryGetValue(source, out var original))
                        original.Uses.Add($"superimposed profile {row.Alignment} / {row.Profile}");
                }
                foreach (ObjectId aid in result.AlignmentIds)
                {
                    var al = (Alignment)tr.GetObject(aid, OpenMode.ForRead);
                    foreach (var v in ProfileLabels.Views(tr, al))
                    {
                        foreach (ProfileOverride o in v.GraphOverrides)
                            if (o.Draw && byId.TryGetValue(o.ProfileId, out var r)) r.Uses.Add("profile view " + v.Name);
                        foreach (ProfileViewBandItem b in v.Bands.GetTopBandItems().Cast<ProfileViewBandItem>()
                            .Concat(v.Bands.GetBottomBandItems().Cast<ProfileViewBandItem>()))
                            foreach (ObjectId id in new[] { b.Profile1Id, b.Profile2Id }.Distinct())
                                if (byId.TryGetValue(id, out var r)) r.Uses.Add($"band {b.BandType} ({StyleName(tr, b.BandStyleId)}) in {v.Name}");
                    }
                }
                foreach (ObjectId cid in civil.CorridorCollection)
                {
                    var corridor = (Corridor)tr.GetObject(cid, OpenMode.ForRead);
                    foreach (Baseline baseline in corridor.Baselines)
                    {
                        if (!baseline.IsFeatureLineBased() && byId.TryGetValue(baseline.ProfileId, out var r))
                            r.Uses.Add($"corridor {corridor.Name}, baseline {baseline.Name}");
                        foreach (BaselineRegion region in baseline.BaselineRegions)
                            foreach (OffsetBaseline offset in region.OffsetBaselines)
                                if (!offset.IsFeatureLineBased() && byId.TryGetValue(offset.ProfileId, out var o))
                                    o.Uses.Add($"corridor {corridor.Name}, baseline {baseline.Name}, offset {offset.Name}");
                    }
                }
                foreach (var row in result.Rows) row.Uses = row.Uses.Distinct().ToList();
                if (owned != null) owned.Commit();
            }
            MarkDuplicates(result.Rows);
            return result;
        }

        internal static string StyleName(Transaction tr, ObjectId id) => id.IsNull ? "" :
            (tr.GetObject(id, OpenMode.ForRead) as StyleBase)?.Name ?? "";

        internal static string ReadOnlyReason(Transaction tr, Profile p, Alignment al)
        {
            if (p.IsReferenceObject || p.IsReadOnlyReferenceObject || p.IsReferenceSubObject)
                return "Data reference / shared reference: edit the source drawing.";
            if (al.IsReferenceObject || al.IsReadOnlyReferenceObject || al.IsReferenceSubObject)
                return "Parent alignment is a reference: edit the source drawing.";
            foreach (var e in new Autodesk.AutoCAD.DatabaseServices.Entity[] { p, al })
            {
                var layer = (LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead);
                if (layer.IsLocked) return "Locked layer: " + layer.Name + ".";
                if (layer.IsDependent) return "Xref-dependent layer: edit the source drawing.";
                if (tr.GetObject(e.OwnerId, OpenMode.ForRead) is BlockTableRecord block && block.IsFromExternalReference)
                    return "Object belongs to an xref: edit the source drawing.";
            }
            return "";
        }

        /// <summary>Only identical EG samples with the same real surface, offset and update mode are cleanup candidates.
        /// An offset or shortened profile is useful data, even though it uses the same surface.</summary>
        private static void MarkDuplicates(List<ProfileRow> rows)
        {
            var groups = rows.Where(r => r.IsSurfaceProfile && !r.IsEmpty && !r.SourceSurfaceId.IsNull && r.Offset.HasValue &&
                    r.UpdateMode.HasValue && r.Start.HasValue && r.End.HasValue && r.Segments is { Count: > 0 })
                .GroupBy(r => (r.AlignmentId, r.SourceSurfaceId, r.Offset, r.UpdateMode));
            foreach (var g in groups)
            {
                var originals = new List<ProfileRow>();
                foreach (var r in g.OrderBy(r => r.Profile.Length).ThenBy(r => r.Profile, StringComparer.OrdinalIgnoreCase))
                {
                    r.IsDuplicate = originals.Any(o => o.Start == r.Start && o.End == r.End && o.Segments.SequenceEqual(r.Segments));
                    if (!r.IsDuplicate) originals.Add(r);
                }
            }
        }

        private static void ResolveSurface(ProfileRow row, Alignment al, Profile p, List<CivilSurface> surfaces)
        {
            if (!row.Start.HasValue || !row.End.HasValue) { row.Match = "none"; return; }
            double s0 = row.Start.Value, s1 = row.End.Value;

            // Sample the profile once, then test each surface at the same plan points.
            var pts = new List<(double x, double y, double z)>();
            for (int i = 1; i <= Samples; i++)
            {
                double st = s0 + (s1 - s0) * i / (Samples + 1.0);
                try
                {
                    double z = p.ElevationAt(st);
                    double x = 0, y = 0;
                    al.PointLocation(st, 0, ref x, ref y);
                    pts.Add((x, y, z));
                }
                catch { /* gap in the profile */ }
            }

            foreach (var s in surfaces)
            {
                int tested = 0, hits = 0;
                foreach (var pt in pts)
                {
                    double se;
                    try { se = s.FindElevationAtXY(pt.x, pt.y); }
                    catch { continue; } // outside the surface
                    tested++;
                    if (Math.Abs(se - pt.z) <= Tolerance) hits++;
                }
                if (hits >= Math.Min(MinHits, pts.Count) && hits > 0 && hits >= 0.9 * tested)
                    row.Candidates.Add(s.Name);
            }

            if (row.Candidates.Count == 1)
            {
                row.Surface = row.Candidates[0];
                row.Match = "geometry";
                return;
            }

            if (row.Candidates.Count > 1)
            {
                string byName = LongestNameIn(row.Profile, row.Candidates);
                if (byName != null)
                {
                    row.Surface = byName;
                    row.Match = "geometry + name";
                }
                else
                {
                    row.Surface = string.Join(" / ", row.Candidates);
                    row.Match = ProfileRow.MatchAmbiguous;
                }
                return;
            }

            // No geometric match (surface rebuilt/changed since, or profile out of date): fall back to the name.
            string nameOnly = LongestNameIn(row.Profile, surfaces.Select(s => s.Name));
            if (nameOnly != null)
            {
                row.Surface = nameOnly;
                row.Match = "name only";
            }
            else
            {
                row.Match = "none";
            }
        }

        /// <summary>The longest surface name contained in the profile name, if exactly one is longest.</summary>
        private static string LongestNameIn(string profileName, IEnumerable<string> surfaceNames)
        {
            var hits = surfaceNames
                .Where(n => !string.IsNullOrEmpty(n) && profileName.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(n => n.Length)
                .ToList();
            if (hits.Count == 0) return null;
            if (hits.Count > 1 && hits[0].Length == hits[1].Length) return null;
            return hits[0];
        }
    }
}
