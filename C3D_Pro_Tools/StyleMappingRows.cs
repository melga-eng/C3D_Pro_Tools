using System;
using System.Collections.Generic;
using System.Linq;

namespace C3DProTools
{
    /// <summary>Detached values: safe after the drawing database has been disposed.</summary>
    internal sealed class StyleMappingRow
    {
        public string Collection { get; set; } = "";
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public int Count { get; set; }
        public string Key => Collection + "|" + Name.ToUpperInvariant();
    }

    internal static class StyleMappingRows
    {
        /// <summary>Each input sequence is one drawing; a name counts at most once per drawing.</summary>
        public static List<StyleMappingRow> Union(IEnumerable<IEnumerable<StyleMappingRow>> drawings, IEnumerable<StyleMappingRow> template)
        {
            var standard = new HashSet<string>(template.Select(s => s.Key));
            return drawings.SelectMany(d => d.GroupBy(s => s.Key).Select(g => g.First()))
                .Where(s => !standard.Contains(s.Key)).GroupBy(s => s.Key)
                .Select(g => new StyleMappingRow { Collection = g.First().Collection, Name = g.First().Name,
                    Category = g.First().Category, Count = g.Count() })
                .OrderBy(s => s.Collection, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
