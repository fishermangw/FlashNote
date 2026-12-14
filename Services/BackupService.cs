using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace FlashNote.Services;

// 备份同读写及迁移一样由调用者持有 LibraryIO.Gate。恢复始终创建独立库。
public static class BackupService
{
    private const long MaxTotal = 2L * 1024 * 1024 * 1024;
    private const int MaxFiles = 50_000;
    private const string DailyFormat = "'FlashNote-'yyyy-MM-dd'.zip'";

    // ZipArchiveEntry.Open 不核对解压后的 CRC，拒绝等长但已损坏的备份。
    private static readonly uint[] CrcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xedb88320u);
            table[i] = value;
        }
        return table;
    }

    public static void Daily(string libraryPath)
    {
        var folder = Path.Combine(libraryPath, ".backups");
        RequireLibrary(libraryPath);
        RejectLink(folder);
        Directory.CreateDirectory(folder);
        var today = DateTime.Today;
        var path = Path.Combine(folder, today.ToString(DailyFormat, CultureInfo.InvariantCulture));
        RejectLink(path);
        if (!File.Exists(path)) Export(libraryPath, path);

        foreach (var file in Directory.EnumerateFiles(folder, "FlashNote-*.zip"))
        {
            if (DateTime.TryParseExact(Path.GetFileName(file), DailyFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) && date < today.AddDays(-6) && !LibraryIO.IsLink(file))
                File.Delete(file);
        }
    }

    public static void Export(string libraryPath, string zipPath)
    {
        RequireLibrary(libraryPath);
        var target = Path.GetFullPath(zipPath);
        RejectLink(target);
        if (!Path.GetExtension(target).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("备份文件必须使用 .zip 扩展名。");
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $".backup-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var file in EnumerateData(libraryPath))
                {
                    RejectLink(file);
                    var relative = Path.GetRelativePath(libraryPath, file).Replace(Path.DirectorySeparatorChar, '/');
                    using var input = File.OpenRead(file);
                    Validate(relative, input.Length, names, ref total);
                    var entry = archive.CreateEntry(relative, CompressionLevel.Fastest);
                    using var output = entry.Open();
                    input.CopyTo(output);
                }
            }
            File.Move(temp, target, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }

    public static void Restore(string zipPath, string newLibraryPath)
    {
        RejectLink(zipPath);
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newLibraryPath));
        RejectLink(target);
        if (File.Exists(target) || Directory.Exists(target) || !LibraryIO.IsSafeName(Path.GetFileName(target)))
            throw new IOException("恢复需要一个尚不存在的独立目录。");

        // 只允许固定目录下一层文件。限制条目数和实际解压数据，拒绝链接及 Windows 文件名冲突。
        using var archive = ZipFile.OpenRead(zipPath);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var attrs = entry.ExternalAttributes;
            if (((attrs >> 16) & 0xF000) is not (0 or 0x8000) ||
                (attrs & (int)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("备份包含特殊文件。");
            Validate(entry.FullName, entry.Length, names, ref total);
        }

        var staging = Path.Combine(Path.GetDirectoryName(target)!, $".restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            Directory.CreateDirectory(Path.Combine(staging, "Notes"));
            Directory.CreateDirectory(Path.Combine(staging, "images"));
            var buffer = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                var path = Path.Combine(staging, entry.FullName);
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                using var input = entry.Open();
                var crc = uint.MaxValue;
                long remaining = entry.Length;
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    if ((remaining -= read) < 0) throw new InvalidDataException("备份超出声明的文件大小。");
                    for (var i = 0; i < read; i++)
                        crc = CrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
                    output.Write(buffer, 0, read);
                }
                if (remaining != 0 || ~crc != entry.Crc32) throw new InvalidDataException("备份文件不完整或已损坏。");
            }
            Directory.Move(staging, target);
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    private static IEnumerable<string> EnumerateData(string library)
    {
        var tags = Path.Combine(library, "tags.json");
        if (File.Exists(tags)) yield return tags;
        foreach (var path in Directory.EnumerateFiles(Path.Combine(library, "Notes"), "*"))
            if (Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase)) yield return path;
        var images = Path.Combine(library, "images");
        if (!Directory.Exists(images)) yield break;
        RejectLink(images);
        foreach (var path in Directory.EnumerateFiles(images))
            if (IsImage(path)) yield return path;
    }

    private static bool IsImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp";

    private static void Validate(string name, long size, HashSet<string> names, ref long total)
    {
        var allowed = name == "tags.json" ||
            (name.StartsWith("Notes/", StringComparison.Ordinal) &&
             name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && LibraryIO.IsSafeName(name[6..^3])) ||
            (name.StartsWith("images/", StringComparison.Ordinal) && IsImage(name) && LibraryIO.IsSafeName(name[7..]));
        if (!allowed || !names.Add(name)) throw new InvalidDataException("备份中包含非法路径或重复文件。");
        if (size < 0 || size > 128L * 1024 * 1024 || names.Count > MaxFiles || size > MaxTotal - total)
            throw new InvalidDataException("备份超出限制（单个文件 128 MiB，合计 2 GiB，最多 5 万个文件）。");
        total += size;
    }

    private static void RequireLibrary(string path)
    {
        var notes = Path.Combine(path, "Notes");
        if (!Directory.Exists(notes)) throw new DirectoryNotFoundException("找不到笔记库。");
        RejectLink(notes);
    }

    private static void RejectLink(string path)
    {
        if (LibraryIO.IsLink(path)) throw new IOException("备份不能包含符号链接或目录链接。");
    }
}
