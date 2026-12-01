using System;
using System.Linq;

namespace C3DProTools.Shared
{
    /// <summary>
    /// Wet, Dry or Other for a clash test's partner (2026-12-01, your request: clearances for wet utilities, some of them,
    /// higher than for dry). Read from the test name, so NWC Organizer, Run Clash Tests and Clash Grouper all agree:
    /// "04 ICT | A_ICT vs PR-Storm Drainage [CLR 300mm] [Central]" is Wet.
    /// </summary>
    public static class PartnerKind
    {
        public const string Wet = "Wet", Dry = "Dry", Other = "Other";
        public static readonly string[] All = { Wet, Dry, Other };

        static readonly string[] WetWords = { "STORM", "DRAIN", "SEW", "FIRE", "WET", "WATER", "HYD", "POT", "IRR", "FUEL" };
        static readonly string[] DryWords = { "DRY", "AGL", "ELECTRIC", "TELECOM", "MET SYSTEMS", "ICT", "SUBSTATION" };

        /// <summary>"PR-Storm Drainage" from "04 ICT | A_ICT vs PR-Storm Drainage [CLR 300mm] [Central]"; "" when there is no " vs ".</summary>
        public static string PartnerOf(string testName)
        {
            string n = testName ?? "";
            int vs = n.IndexOf(" vs ", StringComparison.Ordinal);
            if (vs < 0) return "";
            string rest = n.Substring(vs + 4);
            int tag = rest.IndexOf(" [", StringComparison.Ordinal);
            return (tag >= 0 ? rest.Substring(0, tag) : rest).Trim();
        }

        /// <summary>
        /// The kind of a partner name, or of a whole test name (its partner is read first; a test name with no " vs " partner,
        /// like "04 ICT | Internal checks [North]", is Other: review finding 2026-12-01).
        /// </summary>
        public static string Of(string partnerOrTest)
        {
            string s = partnerOrTest ?? "";
            string p = s.Contains(" | ") || s.Contains(" vs ") ? PartnerOf(s) : s;
            string u = p.ToUpperInvariant();
            if (WetWords.Any(u.Contains)) return Wet;
            if (DryWords.Any(u.Contains)) return Dry;
            return Other;
        }
    }
}
