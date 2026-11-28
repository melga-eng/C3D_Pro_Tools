using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.DatabaseServices;

namespace C3DProTools.ProfileTool
{
    /// <summary>Rebuild a layout in the operation's transaction. CreateStaticFGFromProfile cannot copy an FG source.
    /// PVIs create the tangents; each attached vertical curve is reconstructed using its actual type and parameters.</summary>
    internal static class ProfileLayoutCopy
    {
        private const double Tolerance = 1e-7;

        internal static ObjectId Create(Transaction tr, Profile source, string name, ObjectId emptyLabelSet)
        {
            var pvis = source.PVIs.ToList();
            var curves = source.Entities.Where(e => e.EntityType != ProfileEntityType.Tangent).OrderBy(e => e.StartStation).ToList();
            var attachedAt = new Dictionary<uint, int>();
            for (int i = 0; i < pvis.Count; i++)
            {
                if (pvis[i].PVIType is ProfileEntityType.Tangent or ProfileEntityType.None) continue;
                var curve = pvis[i].VerticalCurve;
                if (curve == null || !attachedAt.TryAdd(curve.EntityId, i))
                    throw new InvalidOperationException($"Layout copy cannot identify {pvis[i].PVIType} at PVI {pvis[i].RawStation:G17}.");
            }
            foreach (var curve in curves)
                if (curve is not (ProfileParabolaSymmetric or ProfileParabolaAsymmetric or ProfileCircular) || !attachedAt.ContainsKey(curve.EntityId))
                    throw new InvalidOperationException($"Layout copy cannot reproduce {curve.EntityType} at station {curve.StartStation:G17}: no supported PVI-attached curve.");

            ObjectId id = Profile.CreateByLayout(name, source.AlignmentId, source.LayerId, source.StyleId, emptyLabelSet);
            var target = (Profile)tr.GetObject(id, OpenMode.ForWrite);
            foreach (var pvi in pvis)
            {
                try { target.PVIs.AddPVI(pvi.RawStation, pvi.Elevation); }
                catch (Exception ex)
                { throw new InvalidOperationException($"Layout copy cannot reproduce PVI at raw station {pvi.RawStation:G17}: {ex.Message}", ex); }
            }
            if (target.PVIs.Count != pvis.Count)
                throw new InvalidOperationException("Layout copy produced a different number of PVIs.");
            // A single PVI is invalid in the Civil API. Only inspect after the complete tangent chain exists.
            for (int i = 0; i < pvis.Count; i++)
            {
                if (Math.Abs(target.PVIs[i].RawStation - pvis[i].RawStation) > Tolerance)
                    throw new InvalidOperationException($"Layout copy cannot preserve PVI raw station {pvis[i].RawStation:G17}.");
            }
            foreach (var curve in curves)
            {
                int pviIndex = attachedAt[curve.EntityId];
                try
                {
                    var pvi = target.PVIs[pviIndex];
                    ProfileEntity made = curve switch
                    {
                        ProfileParabolaSymmetric symmetric => target.Entities.AddFreeSymmetricParabolaByPVIAndCurveLength(pvi, symmetric.Length),
                        ProfileParabolaAsymmetric asymmetric => target.Entities.AddFreeAsymmetricParabolaByPVIAndLengths(pvi, asymmetric.AsymmetricLength1, asymmetric.AsymmetricLength2),
                        ProfileCircular circular => target.Entities.AddFreeCircularCurveByPVIAndRadius(pvi, circular.Radius),
                        _ => throw new InvalidOperationException("Unsupported curve type.")
                    };
                    VerifyParameters(curve, made);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Layout copy cannot reproduce {curve.EntityType} at PVI raw station {pvis[pviIndex].RawStation:G17}: {ex.Message}", ex);
                }
            }
            return id;
        }

        /// <summary>In addition to the operation's boundary/PVI/elevation checks, check the defining curve parameters.</summary>
        internal static void VerifyParameters(ProfileEntity source, ProfileEntity copy)
        {
            void Equal(double a, double b, string field)
            {
                if (!double.IsFinite(a) || !double.IsFinite(b) || Math.Abs(a - b) > Tolerance)
                    throw new InvalidOperationException($"{source.EntityType} {field} differs ({a:G17} / {b:G17}).");
            }
            if (source.EntityType != copy.EntityType)
                throw new InvalidOperationException($"Curve type differs: {source.EntityType} / {copy.EntityType}.");
            switch (source)
            {
                case ProfileParabolaSymmetric a when copy is ProfileParabolaSymmetric b:
                    Equal(a.Length, b.Length, "length");
                    Equal(a.PVIStation, b.PVIStation, "PVI station"); Equal(a.PVIElevation, b.PVIElevation, "PVI elevation");
                    Equal(a.GradeIn, b.GradeIn, "grade in"); Equal(a.GradeOut, b.GradeOut, "grade out");
                    if (a.CurveType != b.CurveType) throw new InvalidOperationException("ParabolaSymmetric crest/sag type differs.");
                    break;
                case ProfileParabolaAsymmetric a when copy is ProfileParabolaAsymmetric b:
                    Equal(a.AsymmetricLength1, b.AsymmetricLength1, "length in"); Equal(a.AsymmetricLength2, b.AsymmetricLength2, "length out");
                    Equal(a.PVIStation, b.PVIStation, "PVI station"); Equal(a.PVIElevation, b.PVIElevation, "PVI elevation");
                    Equal(a.GradeIn, b.GradeIn, "grade in"); Equal(a.GradeOut, b.GradeOut, "grade out");
                    if (a.CurveType != b.CurveType) throw new InvalidOperationException("ParabolaAsymmetric crest/sag type differs.");
                    break;
                case ProfileCircular a when copy is ProfileCircular b:
                    Equal(a.Radius, b.Radius, "radius"); Equal(a.Length, b.Length, "length");
                    Equal(a.PVIStation, b.PVIStation, "PVI station"); Equal(a.PVIElevation, b.PVIElevation, "PVI elevation");
                    Equal(a.GradeIn, b.GradeIn, "grade in"); Equal(a.GradeOut, b.GradeOut, "grade out");
                    if (a.CurveType != b.CurveType) throw new InvalidOperationException("Circular crest/sag type differs.");
                    break;
                case ProfileTangent: break;
                default: throw new InvalidOperationException("Layout copy cannot verify curve type " + source.EntityType + ".");
            }
        }
    }
}
