using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Navis.ClashMatrix
{
    /// <summary>
    /// Model check (2026-11-30, your request: "run clash test against everything as I do in any other utility but with certain
    /// models I select"): the chosen models take a network's place in copies of that network's tests. The copies are named
    /// "Model check | ..." so they show as their own "Model check" network in Run Clash Tests and keep the area and [IFC] tags.
    /// </summary>
    public static class ModelCheck
    {
        public const string Network = "Model check";   // distinctive: Remove deletes tests by this name (review finding)

        /// <summary>"07 AGL Primary | B_AGL Primary vs PR-Storm Drainage [IFC] [North]" checked with "010001-AGL" is
        /// "Model check | B_010001-AGL vs PR-Storm Drainage [IFC] [North]".</summary>
        public static string Name(string template, string label)
        {
            string rest = template ?? "";
            int bar = rest.IndexOf(" | ", StringComparison.Ordinal);
            if (bar >= 0) rest = rest.Substring(bar + 3);
            var m = Regex.Match(rest, @"^([ABC]_)?(.*?) vs (.*)$");
            return Network + " | " + (m.Success ? m.Groups[1].Value + label + " vs " + m.Groups[3].Value : label + " vs " + rest);
        }

        public static bool IsCheck(string name) => TestNames.NetworkOf(name) == Network;

        /// <summary>The models' short name for the test names: one file name, or the first and how many more.</summary>
        public static string Label(IEnumerable<string> files)
        {
            var names = files.Select(f => Path.GetFileNameWithoutExtension(f ?? "")).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0) return "models";
            string first = Short(names[0]);
            return names.Count == 1 ? first : first + " +" + (names.Count - 1);
        }

        /// <summary>A KSIA file name is long ("AF00020136002D-C00122-JCB-ZZ-MOD-EL-XX-010001-AGL"): from the document number on.</summary>
        public static string Short(string name)
        {
            var m = Regex.Match(name, @"-(?:MOD)-[A-Z]{2}-[A-Z]{2}-(.+)$");
            string s = m.Success ? m.Groups[1].Value : name;
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }
    }
}
