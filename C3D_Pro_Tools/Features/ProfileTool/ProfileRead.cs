using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.DatabaseServices;
using AcException = Autodesk.AutoCAD.Runtime.Exception;

namespace C3DProTools.ProfileTool
{
    /// <summary>Optional Civil metadata can throw eNullObjectId/eNotApplicable instead of returning an empty value.
    /// Keep that distinction: listing tolerates missing metadata; copy and duplicate checks require known values.</summary>
    internal static class ProfileRead
    {
        internal static ObjectId DataSourceId(Profile profile)
        {
            // Layout profiles throw InvalidOperationException ("No support for this ProfileType"), others eNullObjectId.
            try { return profile.DataSourceId; }
            catch (AcException) { return ObjectId.Null; }
            catch (InvalidOperationException) { return ObjectId.Null; }
        }

        internal static T? Optional<T>(Func<T> read) where T : struct
        {
            try { return read(); }
            catch (AcException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (NotImplementedException) { return null; }
        }

        internal static double? Offset(Profile profile) => profile.ProfileType == ProfileType.EG ? Optional(() => profile.Offset) : null;
        // Autodesk documents the getter for these three types only; layout profiles do not have an update mode.
        internal static ProfileUpdateType? UpdateMode(Profile profile) =>
            profile.ProfileType is ProfileType.EG or ProfileType.Superimposed or ProfileType.CorridorFeature
                ? Optional(() => profile.UpdateMode) : null;
        internal static double? StartingStation(Profile profile) => Optional(() => profile.StartingStation);
        internal static double? EndingStation(Profile profile) => Optional(() => profile.EndingStation);
        internal static int? EntityCount(Profile profile) => Optional(() => profile.Entities.Count);
        internal static int? PviCount(Profile profile) => Optional(() => profile.PVIs.Count);
        internal static bool? HasDesignDependencies(Profile profile) => Optional(() =>
            profile.UseDesignCriteriaFile || profile.UseDesignCheckSet || profile.DesignSpeedBased);

        internal static List<(ProfileEntityType type, double s0, double z0, double s1, double z1)> SurfaceSegments(Profile profile)
        {
            try
            {
                return profile.Entities.OrderBy(e => e.StartStation).Select(e =>
                    (e.EntityType, e.StartStation, e.StartElevation, e.EndStation, e.EndElevation)).ToList();
            }
            catch (AcException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal static T Required<T>(T? value, string property) where T : struct => value ??
            throw new InvalidOperationException("Profile " + property + " is unavailable; cannot copy faithfully.");
    }
}
