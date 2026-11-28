using System;
using System.Collections.Generic;

namespace C3DProTools
{
    // =====================================================================================================================
    // Batch Clean Up (2026-11-28, the user: "start batch Clean Up with Codex"). The shared contract between the two halves:
    //   - Codex: the engine (CleanBatchOperation.Run, settings JSON load/save, the no-window command C3DPROCLEANBATCH, the
    //     drawing test). It fills these types.
    //   - Claude: the Batch window in Drawing Cleaner. It fills CleanBatchSettings and shows CleanBatchResult rows.
    // Rules: originals are never written; each cleaned copy is saved into OutputFolder (never over its source); a drawing
    // that is open, locked or read-only is skipped and the batch goes on; one result per drawing.
    // =====================================================================================================================

    /// <summary>What one batch run cleans and where the copies go. Plain data (JSON for the no-window command).</summary>
    internal sealed class CleanBatchSettings
    {
        public static CleanBatchSettings Load(string path) => CleanBatchOperation.Load(path);
        public void Save(string path) => CleanBatchOperation.Save(path, this);

        /// <summary>Single drawings chosen by the user.</summary>
        public List<string> Files { get; set; } = new List<string>();
        /// <summary>A folder whose drawings are all cleaned (with <see cref="IncludeSubfolders"/>); empty for none.</summary>
        public string Folder { get; set; } = "";
        public bool IncludeSubfolders { get; set; }
        /// <summary>Where the cleaned copies are saved (required; never a source's own folder when the name would collide).</summary>
        public string OutputFolder { get; set; } = "";
        /// <summary>Added to each copy's file name, e.g. "A.dwg" -> "A_clean.dwg"; empty keeps the name (other folder).</summary>
        public string Suffix { get; set; } = "";
        /// <summary>What is removed, as the Drawing Cleaner window offers it.</summary>
        public CleanBatchOptions Options { get; set; } = new CleanBatchOptions();
    }

    /// <summary>The Drawing Cleaner options in plain form (CleanupOptions has read-only sets and enums).</summary>
    internal sealed class CleanBatchOptions
    {
        public bool Corridors { get; set; }
        public bool Surfaces { get; set; }
        public bool Alignments { get; set; }
        public bool CogoPoints { get; set; }
        public bool FeatureLines { get; set; }
        public bool Parcels { get; set; }
        public bool LabelsTables { get; set; }
        public bool Annotations { get; set; }
        public bool Blocks { get; set; }
        public bool CadGeometry { get; set; }
        public bool Sheets { get; set; }
        public bool DeepPurge { get; set; } = true;
        /// <summary>Keep, DetachUnreferenced, DetachAll or Bind (names of XrefHandling).</summary>
        public string Xrefs { get; set; } = "Keep";
        /// <summary>Leave or Strip (names of DataReferenceHandling).</summary>
        public string DataReferences { get; set; } = "Leave";
        /// <summary>Gravity / pressure networks to delete, by name, in every drawing that has them (others kept).</summary>
        public List<string> GravityNetworks { get; set; } = new List<string>();
        public List<string> PressureNetworks { get; set; } = new List<string>();
    }

    /// <summary>One drawing's outcome.</summary>
    internal sealed class CleanBatchResult
    {
        public string File { get; set; } = "";
        public string Output { get; set; } = "";
        /// <summary>"Done", "Done with problems", "Skipped" or "Failed: why".</summary>
        public string Status { get; set; } = "";
        public int Deleted { get; set; }
        public int SheetsRemoved { get; set; }
        public int Purged { get; set; }
        /// <summary>Objects that could not be deleted.</summary>
        public int NotDeleted { get; set; }
        public long BytesBefore { get; set; }
        public long BytesAfter { get; set; }
        public string Note { get; set; } = "";
    }
}
