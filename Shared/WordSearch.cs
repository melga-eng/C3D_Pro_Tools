using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Shared
{
    /// <summary>All words, -excluded words, and * within words. Shared by drawing tools and Clash Grouper.</summary>
    public static class WordSearch
    {
        public static bool Matches(string text, string query)
        {
            text = text ?? "";
            foreach (string word in (query ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                bool exclude = word.StartsWith("-") && word.Length > 1;
                string w = exclude ? word.Substring(1) : word;
                string pattern = string.Join(".*", w.Split('*').Select(Regex.Escape));
                bool found = Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (found == exclude) return false;
            }
            return true;
        }
    }
}
