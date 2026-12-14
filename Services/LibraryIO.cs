using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace FlashNote.Services;

/// <summary>Shared boundary for the store, migration, backup and sync. Do not wait on network I/O while holding the gate.</summary>
public static class LibraryIO
{
    public static SemaphoreSlim Gate { get; } = new(1, 1);
    private static readonly Lazy<string> LocalId = new(LoadInstallationId);
    public static string DeviceId => LocalId.Value;

    private static string LoadInstallationId()
    {
#if FLASHNOTE_CHECKS
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "profile");
#else
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashNote");
#endif
        if (IsLink(dir)) throw new IOException("设备标识目录无效。");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "installation.id");
        if (IsLink(path)) throw new IOException("设备标识路径无效。");
        if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path), out var id)) return id.ToString("N");
        var value = Guid.NewGuid().ToString("N");
        AtomicWrite(path, value);
        return value;
    }

    // Reject device names and ambiguous Windows paths on every platform, including during ZIP import.
    public static bool IsSafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name != name.Trim() ||
            name.EndsWith('.') || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c))) return false;
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
              "0123456789¹²³".Contains(stem[3]));
    }

    public static bool IsLink(string path)
    {
        // Check parent junctions too, including when the final file does not yet exist.
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return false;
    }

    public static void AtomicWrite(string path, string content) =>
        AtomicWriteBytes(path, new UTF8Encoding(false, true).GetBytes(content));

    public static void AtomicWriteBytes(string path, byte[] bytes)
    {
        path = Path.GetFullPath(path);
        if (IsLink(path)) throw new IOException("不能写入链接目录或文件。");
        var parent = Path.GetDirectoryName(path)!;
        var temp = Path.Combine(parent, $".flash-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }
}
