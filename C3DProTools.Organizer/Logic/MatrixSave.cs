using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C3DProTools.Navis.ClashMatrix;

namespace C3DProTools.Organizer;

/// <summary>
/// Saving the clash matrix from the organizer (review finding 2026-12-01): the workbook writer rewrites the whole file, so
/// anything it does not write (your own sheets, extra columns) would be lost. Then the changes go into a new workbook beside
/// it and yours stays as it is.
/// </summary>
public static class MatrixSave
{
    /// <summary>What a rewrite would drop: sheets, and columns beyond the ones the writer fills.</summary>
    public static List<string> WouldLose(string current, string rewritten)
    {
        var before = WorkbookTables.Read(current);
        var after = WorkbookTables.Read(rewritten);
        var lost = new List<string>();
        foreach (var sheet in before)
        {
            if (!after.TryGetValue(sheet.Key, out var rows)) { if (sheet.Value.Any(r => r.Any(c => c.Trim().Length > 0))) lost.Add("the sheet \"" + sheet.Key + "\""); continue; }
            int width = rows.Count == 0 ? 0 : rows.Max(r => r.Length);
            bool extra = sheet.Value.Any(r => r.Skip(width).Any(c => c.Trim().Length > 0));
            if (extra) lost.Add("extra columns on \"" + sheet.Key + "\"");
        }
        return lost;
    }

    /// <returns>The workbook written to: the same one (a backup beside it first), or a new one when the same would lose content.</returns>
    public static (string Path, List<string> Lost) Save(string path, MatrixDefinition m, DateTime now)
    {
        string temp = Path.Combine(Path.GetTempPath(), "organizer-matrix-" + Guid.NewGuid().ToString("N") + ".xlsx");
        MatrixWorkbook.Write(temp, m);
        try
        {
            var lost = WouldLose(path, temp);
            if (lost.Count > 0)
            {
                string fresh = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_Organizer_" + now.ToString("yyyyMMdd-HHmm") + ".xlsx");
                File.Copy(temp, fresh, false);
                return (fresh, lost);
            }
            File.Copy(path, path + ".backup-" + now.ToString("yyyyMMdd-HHmmss-fff"), false);
            File.Copy(temp, path, true);
            return (path, lost);
        }
        finally { File.Delete(temp); }
    }
}
