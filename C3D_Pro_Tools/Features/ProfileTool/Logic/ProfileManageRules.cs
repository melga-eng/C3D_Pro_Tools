using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using C3DProTools.Shared;

namespace C3DProTools.ProfileTool
{
    public enum ProfileManageAction { Edit, Rename, Copy, Delete, CreateSurface }

    /// <summary>Drawing handles and strings only. A null property means leave it alone; an empty description clears it.</summary>
    public sealed class ProfileEdit
    {
        public string Handle { get; set; } = "";
        public string Name { get; set; }
        public string Description { get; set; }
    }

    public sealed class ProfileRenameOptions
    {
        public string Find { get; set; } = "";
        public string Replace { get; set; } = "";
        public string Prefix { get; set; } = "";
        public string Suffix { get; set; } = "";
        /// <summary>Nonempty: use this instead of find/replace and prefix/suffix. Tokens: name, alignment, type, surface.</summary>
        public string Pattern { get; set; } = "";
    }

    public sealed class ProfileManageSettings
    {
        public string Drawing { get; set; } = "";
        public ProfileManageAction Action { get; set; }
        public List<string> Handles { get; set; } = new();
        public List<ProfileEdit> Edits { get; set; } = new();
        public ProfileRenameOptions Rename { get; set; } = new();
        public string Style { get; set; }
        public string LabelSet { get; set; }
        public string Layer { get; set; }
        public string Surface { get; set; } = "";
        public string CreatePattern { get; set; } = "{alignment}_{surface}";
        public bool SkipExisting { get; set; } = true;
        /// <summary>The window sets this only after showing the name-rule warnings in its preview.</summary>
        public bool AcceptNameWarnings { get; set; }
    }

    public sealed class ProfileNameInfo
    {
        public string Handle { get; set; } = "";
        public string AlignmentKey { get; set; } = "";
        public string Alignment { get; set; } = "";
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Surface { get; set; } = "";
        public string ReadOnlyReason { get; set; } = "";
    }

    public sealed class ProfileNamePlan
    {
        public ProfileNameInfo Source { get; set; }
        public string Name { get; set; } = "";
        public string Error { get; set; } = "";
    }

    public sealed class ProfileManageItemResult
    {
        public string Handle { get; set; } = "";
        public string Alignment { get; set; } = "";
        public string Profile { get; set; } = "";
        public string NewName { get; set; } = "";
        public string NewHandle { get; set; } = "";
        public string Status { get; set; } = "Planned";
        public string Message { get; set; } = "";
        public List<string> Uses { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    public sealed class ProfileManageResult
    {
        public List<ProfileManageItemResult> Items { get; set; } = new();
        public bool Committed { get; set; }
        public int Done => Items.Count(i => i.Status == "Done");
        public string Text() => string.Join(Environment.NewLine, Items.Select(i =>
            $"{i.Status}: {i.Alignment} / {i.Profile}" + (i.NewName.Length > 0 ? $" -> {i.NewName}" : "") +
            (i.Message.Length > 0 ? ": " + i.Message : "") +
            (i.Warnings.Count > 0 ? " | " + string.Join("; ", i.Warnings) : "") +
            (i.Uses.Count > 0 ? " | Used by: " + string.Join("; ", i.Uses) : "")));
    }

    public static class ProfileManageRules
    {
        // Civil names are also validated by the host before any name is assigned.
        public static string NameError(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Name cannot be empty.";
            if (name != name.Trim()) return "Remove leading/trailing spaces.";
            // Autodesk: About Object Names / Naming Constraints for Objects and Styles.
            if (name.Any(c => char.IsControl(c) || "<>/\\+\":;?*|,='`".Contains(c)))
                return "Name contains a reserved character (<>/\\+\":;?*|,='` or a control character).";
            return "";
        }

        public static string Expand(string pattern, ProfileNameInfo p)
        {
            var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            { ["name"] = p.Name, ["alignment"] = p.Alignment, ["type"] = p.Type, ["surface"] = p.Surface };
            return Regex.Replace(pattern ?? "", @"\{([^{}]+)\}", m =>
                tokens.TryGetValue(m.Groups[1].Value, out string s) ? s : m.Value);
        }

        public static string Rename(ProfileNameInfo p, ProfileRenameOptions o)
        {
            if (!string.IsNullOrWhiteSpace(o.Pattern)) return Expand(o.Pattern, p);
            // Style Manager's exact rule, including its idempotent prefix/suffix behavior.
            return new RenameRule { Find = o.Find, Replace = o.Replace, AddPrefix = o.Prefix, AddSuffix = o.Suffix }.Apply(p.Name, out _);
        }

        /// <summary>Plan the whole batch. Conflicts include blocked/unchanged targets, and propagate until stable. Swaps are valid.</summary>
        public static List<ProfileNamePlan> Plan(IReadOnlyList<ProfileNameInfo> all, IReadOnlyDictionary<string, string> desired)
        {
            var plan = all.Where(p => desired.ContainsKey(p.Handle)).Select(p => new ProfileNamePlan
            {
                Source = p, Name = desired[p.Handle],
                Error = p.ReadOnlyReason.Length > 0 ? p.ReadOnlyReason : NameError(desired[p.Handle])
            }).ToList();
            foreach (var p in plan)
                if (p.Error.Length == 0 && Regex.IsMatch(p.Name ?? "", "[{}]")) p.Error = "Unknown or unfinished name token.";
            foreach (var group in plan.Where(p => p.Error.Length == 0).GroupBy(p => (p.Source.AlignmentKey, p.Name.ToUpperInvariant())))
                if (group.Count() > 1) foreach (var p in group) p.Error = "Several ticked profiles would have this name on the same alignment.";
            bool changed;
            do
            {
                changed = false;
                var moving = plan.Where(p => p.Error.Length == 0 && p.Name != p.Source.Name).Select(p => p.Source.Handle).ToHashSet();
                foreach (var p in plan.Where(p => p.Error.Length == 0))
                    if (all.Any(a => a.AlignmentKey == p.Source.AlignmentKey && a.Handle != p.Source.Handle &&
                        !moving.Contains(a.Handle) && string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
                    { p.Error = "Name is already used by a profile that will remain on this alignment."; changed = true; }
            } while (changed);
            return plan;
        }

        public static string CopyName(string name, ISet<string> taken)
        {
            string candidate = name + " (copy)";
            if (taken.Add(candidate)) return candidate;
            for (int i = 2; ; i++) if (taken.Add(candidate = name + " " + i)) return candidate;
        }

        public static bool Matches(ProfileNameInfo p, string query, string alignment, string type, string surface) =>
            (string.IsNullOrEmpty(alignment) || p.Alignment == alignment) &&
            (string.IsNullOrEmpty(type) || p.Type == type) &&
            (string.IsNullOrEmpty(surface) || p.Surface == surface) &&
            WordSearch.Matches(string.Join(" ", p.Alignment, p.Name, p.Type, p.Surface), query);
    }
}
