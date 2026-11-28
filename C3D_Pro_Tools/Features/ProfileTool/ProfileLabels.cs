using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;

namespace C3DProTools.ProfileTool
{
    /// <summary>Profile labels belong to each profile view, not to a persistent Profile.LabelSetId (there is no such API).
    /// Read and replace actual groups. All calls use the operation's single transaction; no swallowed write failures.</summary>
    internal static class ProfileLabels
    {
        internal sealed class Definition
        {
            public LabelStyleType Kind;
            public ObjectId Style;
            public double Increment, AnchorValue, Weeding, Height1, Height2;
            public DimensionAnchorOptionType Anchor;
            public StaggerLabelType Stagger;
            public Dictionary<AlignmentPointType, bool> Geometry = new();
            public int Major = -1;
            public double? Start, End;
            public bool StartFromFeature = true, EndFromFeature = true;

            public string Key => string.Join("|", Kind, Style.Handle, Increment, Anchor, AnchorValue, Weeding,
                Height1, Height2, Stagger, string.Join(",", Geometry.Where(k => k.Value).OrderBy(k => k.Key).Select(k => k.Key)));
        }

        internal static List<ProfileView> Views(Transaction tr, Alignment al) => al.GetProfileViewIds().Cast<ObjectId>()
            .Where(id => !id.IsErased).Select(id => (ProfileView)tr.GetObject(id, OpenMode.ForRead)).ToList();

        internal static List<ObjectId> Groups(ProfileView v, ObjectId profile) => v.GraphOverrides.Cast<ProfileOverride>()
            .Where(o => o.ProfileId == profile).SelectMany(o => o.GetProfileLabelGroupIds().Cast<ObjectId>())
            .Where(id => !id.IsErased).Distinct().ToList();

        internal static List<Definition> FromSet(ProfileLabelSetStyle set)
        {
            var result = new List<Definition>();
            int major = -1;
            foreach (ProfileLabelSetItem item in set)
            {
                var d = new Definition
                {
                    Kind = item.LabelStyleType, Style = item.LabelStyleId,
                    Anchor = item.DimensionAnchorOption switch
                    {
                        DimensionAnchorType.FixedElevation => DimensionAnchorOptionType.Elevation,
                        DimensionAnchorType.DistanceAbove => DimensionAnchorOptionType.Above,
                        DimensionAnchorType.DistanceBelow => DimensionAnchorOptionType.Below,
                        DimensionAnchorType.GraphViewTop => DimensionAnchorOptionType.ViewTop,
                        DimensionAnchorType.GraphViewBottom => DimensionAnchorOptionType.ViewBottom,
                        _ => throw new InvalidOperationException("Unsupported dimension anchor in the label set.")
                    },
                    AnchorValue = item.DimensionAnchorValue,
                };
                // StaggerLabel throws for kinds without stagger (line labels, TEST DRAWING 2026-11-28): only where heights apply.
                if (HasHeights(d.Kind)) d.Stagger = item.StaggerLabel;
                switch (d.Kind)
                {
                    case LabelStyleType.ProfileMajorStation: d.Increment = item.Increment; major = result.Count; break;
                    case LabelStyleType.ProfileMinorStation: d.Increment = item.Increment; d.Major = major; break;
                    case LabelStyleType.ProfileGradeBreaks: d.Weeding = item.Weeding; break;
                    case LabelStyleType.ProfileHorizontalGeometryPoint: d.Geometry = item.GetLabeledAlignmentGeometryPoints(); break;
                }
                if (HasHeights(d.Kind)) { d.Height1 = item.StaggerLineHeight1; d.Height2 = item.StaggerLineHeight2; }
                result.Add(d);
            }
            Validate(result);
            return result;
        }

        internal static List<Definition> Read(Transaction tr, ProfileView view, ObjectId profile)
        {
            var result = new List<Definition>();
            var ids = Groups(view, profile);
            // Majors before minors; preserve each minor's actual parent even if there are several majors.
            ids = ids.OrderBy(id => tr.GetObject(id, OpenMode.ForRead) is ProfileMinorStationLabelGroup ? 1 : 0).ToList();
            foreach (ObjectId id in ids)
            {
                var g = (ProfileLabelGroup)tr.GetObject(id, OpenMode.ForRead);
                var d = new Definition { Kind = Kind(g), Style = g.StyleId,
                    Anchor = ((LabelGroup)g).DefaultDimensionAnchorOption, AnchorValue = ((LabelGroup)g).DefaultDimensionAnchorValue };
                if (HasHeights(d.Kind)) d.Stagger = g.AutoStagger;
                if (g is ProfileStationLabelGroup st) { d.Increment = st.Increment; d.Height1 = st.StaggerLineHeight1; d.Height2 = st.StaggerLineHeight2; }
                if (g is ProfileMinorStationLabelGroup minor) d.Major = ids.IndexOf(minor.MajorStationLabelGroup);
                if (g is ProfilePVILabelGroup pvi) { d.Weeding = pvi.Weeding; d.Height1 = pvi.StaggerLineHeight1; d.Height2 = pvi.StaggerLineHeight2; }
                if (g is ProfileHorizontalGeometryPointLabelGroup geo)
                {
                    d.Height1 = geo.StaggerLineHeight1; d.Height2 = geo.StaggerLineHeight2;
                    var options = geo.GetGeometryPointsOptions();
                    foreach (AlignmentPointType point in Enum.GetValues<AlignmentPointType>())
                    {
                        try { d.Geometry[point] = options[point].Selected; }
                        catch (ArgumentException) { /* selector does not contain this enum member */ }
                    }
                }
                d.Start = g.RangeStart; d.End = g.RangeEnd;
                d.StartFromFeature = g.RangeStartFromFeature; d.EndFromFeature = g.RangeEndFromFeature;
                result.Add(d);
            }
            Validate(result);
            return result;
        }

        private static LabelStyleType Kind(ProfileLabelGroup g) => g switch
        {
            ProfileMinorStationLabelGroup => LabelStyleType.ProfileMinorStation,
            ProfileStationLabelGroup => LabelStyleType.ProfileMajorStation,
            ProfileLineLabelGroup => LabelStyleType.ProfileLine,
            ProfilePVILabelGroup => LabelStyleType.ProfileGradeBreaks,
            ProfileSagCurveLabelGroup => LabelStyleType.ProfileSagCurve,
            ProfileCrestCurveLabelGroup => LabelStyleType.ProfileCrestCurve,
            ProfileHorizontalGeometryPointLabelGroup => LabelStyleType.ProfileHorizontalGeometryPoint,
            _ => throw new InvalidOperationException("Cannot reproduce label group " + g.GetType().Name + ".")
        };

        private static bool HasHeights(LabelStyleType kind) => kind is LabelStyleType.ProfileMajorStation
            or LabelStyleType.ProfileMinorStation or LabelStyleType.ProfileGradeBreaks or LabelStyleType.ProfileHorizontalGeometryPoint;

        internal static void Validate(List<Definition> definitions)
        {
            foreach (var d in definitions)
            {
                if (d.Kind is not (LabelStyleType.ProfileMajorStation or LabelStyleType.ProfileMinorStation or LabelStyleType.ProfileLine
                    or LabelStyleType.ProfileGradeBreaks or LabelStyleType.ProfileSagCurve or LabelStyleType.ProfileCrestCurve
                    or LabelStyleType.ProfileHorizontalGeometryPoint))
                    throw new InvalidOperationException("Cannot faithfully apply label kind " + d.Kind + ".");
                if (d.Kind == LabelStyleType.ProfileMinorStation && (d.Major < 0 || d.Major >= definitions.Count ||
                    definitions[d.Major].Kind != LabelStyleType.ProfileMajorStation))
                    throw new InvalidOperationException("Minor station labels require a major station group in this label set.");
                if (d.Kind is LabelStyleType.ProfileMajorStation or LabelStyleType.ProfileMinorStation && d.Increment <= 0)
                    throw new InvalidOperationException("Station label increment must be positive.");
            }
        }

        internal static void Replace(Transaction tr, ProfileView view, ObjectId profile, List<Definition> definitions)
        {
            Validate(definitions);
            view.UpgradeOpen();
            foreach (ObjectId id in Groups(view, profile).OrderBy(id => tr.GetObject(id, OpenMode.ForRead) is ProfileMinorStationLabelGroup ? 0 : 1))
                tr.GetObject(id, OpenMode.ForWrite).Erase();
            var made = new Dictionary<int, ObjectId>();
            foreach (int i in Enumerable.Range(0, definitions.Count).OrderBy(i => definitions[i].Kind == LabelStyleType.ProfileMinorStation ? 1 : 0))
            {
                Definition d = definitions[i];
                ObjectId id = d.Kind switch
                {
                    LabelStyleType.ProfileMajorStation => ProfileStationLabelGroup.CreateMajor(view.ObjectId, profile, d.Style, d.Increment),
                    LabelStyleType.ProfileMinorStation => ProfileMinorStationLabelGroup.Create(d.Style, made[d.Major], d.Increment),
                    LabelStyleType.ProfileLine => ProfileLineLabelGroup.Create(view.ObjectId, profile, d.Style),
                    LabelStyleType.ProfileGradeBreaks => ProfilePVILabelGroup.Create(view.ObjectId, profile, d.Style),
                    LabelStyleType.ProfileSagCurve => ProfileSagCurveLabelGroup.Create(view.ObjectId, profile, d.Style),
                    LabelStyleType.ProfileCrestCurve => ProfileCrestCurveLabelGroup.Create(view.ObjectId, profile, d.Style),
                    LabelStyleType.ProfileHorizontalGeometryPoint => ProfileHorizontalGeometryPointLabelGroup.Create(view.ObjectId, profile, d.Style),
                    _ => throw new InvalidOperationException("Unsupported label type.")
                };
                made[i] = id;
                var g = (ProfileLabelGroup)tr.GetObject(id, OpenMode.ForWrite);
                ((LabelGroup)g).DefaultDimensionAnchorOption = d.Anchor; ((LabelGroup)g).DefaultDimensionAnchorValue = d.AnchorValue; if (HasHeights(d.Kind)) g.AutoStagger = d.Stagger;
                if (g is ProfileStationLabelGroup st) { st.StaggerLineHeight1 = d.Height1; st.StaggerLineHeight2 = d.Height2; }
                if (g is ProfilePVILabelGroup pvi) { pvi.Weeding = d.Weeding; pvi.StaggerLineHeight1 = d.Height1; pvi.StaggerLineHeight2 = d.Height2; }
                if (g is ProfileHorizontalGeometryPointLabelGroup geo)
                {
                    geo.StaggerLineHeight1 = d.Height1; geo.StaggerLineHeight2 = d.Height2;
                    var options = geo.GetGeometryPointsOptions();
                    foreach (var kv in d.Geometry) options[kv.Key].Selected = kv.Value;
                    geo.SetGeometryPointsOptions(options);
                }
                // Civil 3D refuses SetRange while a range end follows the feature (TEST DRAWING 2026-11-28):
                // switch that off, set the range, then restore the source's settings.
                if (d.Start.HasValue && d.End.HasValue && !(d.StartFromFeature && d.EndFromFeature))
                {
                    g.RangeStartFromFeature = false; g.RangeEndFromFeature = false;
                    g.SetRange(d.Start.Value, d.End.Value);
                }
                g.RangeStartFromFeature = d.StartFromFeature; g.RangeEndFromFeature = d.EndFromFeature;
            }
        }

        internal static string Display(Transaction tr, Alignment al, Profile p, IEnumerable<ProfileLabelSetStyle> sets)
        {
            var names = new List<string>();
            foreach (var view in Views(tr, al))
            {
                try
                {
                    var groups = Read(tr, view, p.ObjectId);
                    var matches = new List<string>();
                    foreach (var set in sets)
                    {
                        // One unsupported style template must not hide a later, valid match.
                        try { if (Equivalent(groups, FromSet(set))) matches.Add(set.Name); }
                        catch (InvalidOperationException) { }
                    }
                    names.Add(matches.Count > 0 ? "matches " + string.Join("; ", matches) : groups.Count == 0 ? "(no labels)" : "(custom labels)");
                }
                catch (Exception ex) { names.Add("(custom / unreadable: " + ex.Message + ")"); }
            }
            return names.Count == 0 ? "(no profile views)" : string.Join(" / ", names.Distinct());
        }

        internal static bool Equivalent(List<Definition> a, List<Definition> b, bool ranges = false)
        {
            IEnumerable<string> Keys(List<Definition> definitions) => definitions.Select(d => d.Key +
                // Resolve the parent, not its list index: API enumeration moves minors behind all major groups.
                "|major=" + (d.Major >= 0 ? definitions[d.Major].Key : "") +
                (ranges ? $"|{d.StartFromFeature}|{d.EndFromFeature}|{d.Start}|{d.End}" : ""))
                .OrderBy(s => s, StringComparer.Ordinal);
            return Keys(a).SequenceEqual(Keys(b));
        }
    }
}
