using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace C3DProTools.Organizer;

/// <summary>A model file found on disk.</summary>
public sealed class FoundFile
{
    public string Path { get; set; } = "";
    public long Bytes { get; set; }
    public DateTime ModifiedUtc { get; set; }
    /// <summary>A Desktop Connector placeholder: only in the cloud until made available offline.</summary>
    public bool OnlineOnly { get; set; }
    public static FoundFile Of(string path)
    {
        var i = new FileInfo(path);
        const FileAttributes recall = (FileAttributes)0x00400000 | (FileAttributes)0x00040000; // RecallOnDataAccess, RecallOnOpen
        return new FoundFile { Path = i.FullName, Bytes = i.Length, ModifiedUtc = i.LastWriteTimeUtc, OnlineOnly = (i.Attributes & (recall | FileAttributes.Offline)) != 0 };
    }
}

public static class Inventory
{
    static readonly string[] SkipFolders = { "_Archive", "00-Clash Matrix", "Builds" };

    /// <summary>Every .nwc / .nwd under the roots; archives, the organizer's own data and builds are skipped.</summary>
    public static List<FoundFile> Scan(IEnumerable<string> roots, string? except = null)
    {
        var files = new Dictionary<string, FoundFile>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (string root in roots.Where(Directory.Exists))
        {
            var folders = new Stack<string>(); folders.Push(Path.GetFullPath(root));
            while (folders.Count > 0)
            {
                string folder = folders.Pop();
                if (except != null && ProjectPaths.Inside(folder, except)) continue;
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(folder, "*", options))
                        if (!SkipFolders.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)) folders.Push(sub);
                    foreach (string file in Directory.EnumerateFiles(folder, "*.nw?", options))
                        if (Docs.IsModel(file) && Path.GetFileName(file).IndexOf("_backup_", StringComparison.OrdinalIgnoreCase) < 0)
                            try { files[file] = FoundFile.Of(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return files.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The managed models of the clash folder itself (relative paths), the same skips.</summary>
    public static List<FoundFile> Managed(string root) => Scan(new[] { root });

    /// <summary>Byte-for-byte the same: sizes first, then SHA-256 only when the sizes match.</summary>
    public static bool SameContent(string a, string b)
    {
        var ia = new FileInfo(a); var ib = new FileInfo(b);
        if (!ia.Exists || !ib.Exists || ia.Length != ib.Length) return false;
        return Hash(a) == Hash(b);
    }

    public static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

public static class ProjectPaths
{
    public static bool Inside(string path, string root)
    {
        string full = Path.GetFullPath(path).TrimEnd('\\'), parent = Path.GetFullPath(root).TrimEnd('\\');
        return full.Equals(parent, StringComparison.OrdinalIgnoreCase) || full.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
    }
    public static string Relative(string path, string root) => Path.GetRelativePath(root, path);
    public static string Full(string relative, string root) => Path.GetFullPath(Path.Combine(root, relative));
}
