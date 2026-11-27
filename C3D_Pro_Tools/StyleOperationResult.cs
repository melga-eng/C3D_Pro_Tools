using System.Collections.Generic;

namespace C3DProTools
{
    /// <summary>Counts and messages from one operation; independent of drawing APIs.</summary>
    internal sealed class OpResult
    {
        public readonly string Title;
        public int Changed, Skipped, Failed;
        // Included in Skipped, but report-only purge retention or an already present import needs no user action.
        public int InformationalSkipped;
        public bool HasProblems => Failed > 0 || Skipped > InformationalSkipped;
        public readonly List<string> Log = new List<string>();
        public OpResult(string title) { Title = title; }

        public string Summary(string verb) =>
            $"{Title}: {Changed} {verb}" + (Skipped > 0 ? $", {Skipped} skipped" : "") + (Failed > 0 ? $", {Failed} failed" : "") + ".";

        public void Add(OpResult other)
        {
            Changed += other.Changed; Skipped += other.Skipped; Failed += other.Failed;
            InformationalSkipped += other.InformationalSkipped;
            Log.AddRange(other.Log);
        }
    }
}
