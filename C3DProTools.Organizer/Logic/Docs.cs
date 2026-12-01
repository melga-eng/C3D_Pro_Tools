using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DProTools.Organizer;

/// <summary>
/// What a model file name says (KSIA document naming): AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048491-N4.nwc is document
/// AF00020136002D-C00002-JCB-ZZ-MOD-EL-XX-048491, issued by JCB, number 048491, revision -N4. Plain data, unit tested.
/// </summary>
public static class Docs
{
    static readonly Regex Document = new(@"(?i)^([A-Z]{2}\d{11}[A-Z]-[A-Z]\d{5}-([A-Z]{3})-[A-Z]{2}-MOD-([A-Z]{2})-[A-Z]{2}-(\d{6}|MVDB))(?=$|[_. -])");
    static readonly Regex AreaSuffix = new(@"(?i)_(North|South|Central)$");

    public static bool IsModel(string path)
    {
        string ext = Path.GetExtension(path ?? "");
        return ext.Equals(".nwc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".nwd", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The same model in every copy and revision: the full document number, else the file name without an area suffix.</summary>
    public static string Key(string path)
    {
        string name = Path.GetFileName(path ?? "");
        var m = Document.Match(name);
        if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
        string stem = AreaSuffix.Replace(Path.GetFileNameWithoutExtension(name), "");
        return (stem + Path.GetExtension(name)).ToUpperInvariant();
    }

    /// <summary>FCC (shop drawings), JCB (IFC), GEO, MGC... or "" when the name is not a KSIA document.</summary>
    public static string Issuer(string path)
    {
        var m = Document.Match(Path.GetFileName(path ?? ""));
        return m.Success ? m.Groups[2].Value.ToUpperInvariant() : "";
    }

    /// <summary>The six-digit document number (048491), or "".</summary>
    public static string Number(string path)
    {
        var m = Document.Match(Path.GetFileName(path ?? ""));
        return m.Success ? m.Groups[4].Value.ToUpperInvariant() : "";
    }

    /// <summary>"_North" / "_South" a local copy was given when the same document is used in two areas.</summary>
    public static string Area(string path)
    {
        var m = AreaSuffix.Match(Path.GetFileNameWithoutExtension(path ?? ""));
        return m.Success ? char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value.Substring(1).ToLowerInvariant() : "";
    }

    /// <summary>A short name for screens: "FCC … IC-XX-000503", or the file name.</summary>
    public static string Short(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path ?? "");
        var m = Document.Match(Path.GetFileName(path ?? ""));
        if (!m.Success) return name;
        string doc = m.Groups[1].Value;
        int mod = doc.IndexOf("-MOD-", StringComparison.OrdinalIgnoreCase);
        string tail = doc.Substring(mod + 5) + name.Substring(doc.Length);
        return m.Groups[2].Value.ToUpperInvariant() + " … " + tail;
    }

    /// <summary>The areas a folder path names (\North\, "Dry Networks (South)"), in North, Central, South order.</summary>
    public static List<string> AreasInPath(string path)
    {
        var found = new List<string>();
        foreach (string a in Areas.All)
            if (Regex.IsMatch(path ?? "", @"(?i)(^|[\\/ (_-])" + a + @"($|[\\/ )_.-])")) found.Add(a);
        return found;
    }
}

public static class Areas
{
    public static readonly string[] All = { "North", "Central", "South" };
    public static string Letters(IEnumerable<string> areas) => string.Concat(All.Where(a => areas.Contains(a)).Select(a => a[0]));
}
