using System;
using System.Collections.Generic;

namespace C3DProTools
{
    internal enum XrefHandling { Keep, DetachUnreferenced, DetachAll, Bind }

    internal enum DataReferenceHandling { Leave, Strip }

    /// <summary>What the Drawing Cleaner removes.</summary>
    internal sealed class CleanupOptions
    {
        public bool Corridors, Surfaces, Alignments, CogoPoints, FeatureLines, Parcels;
        public bool LabelsTables, Annotations, Blocks, CadGeometry, Sheets, DeepPurge;
        /// <summary>Names of the networks to delete (all others are kept).</summary>
        public readonly HashSet<string> GravityNetworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> PressureNetworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public XrefHandling Xrefs = XrefHandling.Keep;
        public DataReferenceHandling DataReferences = DataReferenceHandling.Leave;
    }

}
