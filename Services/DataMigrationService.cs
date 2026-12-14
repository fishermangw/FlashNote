using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FlashNote.Services;

public sealed class DataMigrationService
{
    private const int TargetSchemaVersion = 2;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly ConfigService _configService;

    public DataMigrationService(ConfigService configService)
    {
        _configService = configService;
    }

    public MigrationRunSummary MigrateAllLibraries()
    {
        var totalFiles = 0;
        var migratedFiles = 0;
        foreach (var library in _configService.Libraries)
        {
            var result = MigrateLibrary(library.Path);
            totalFiles += result.TotalFiles;
            migratedFiles += result.MigratedFiles;
        }

        return new MigrationRunSummary(_configService.Libraries.Count, totalFiles, migratedFiles);
    }

    public MigrationResult MigrateLibrary(string libraryPath)
    {
        var notes = Path.Combine(libraryPath, "Notes");
        if (!Directory.Exists(notes)) return new MigrationResult(0, 0, null);
        if (LibraryIO.IsLink(notes)) throw new IOException("不能迁移链接目录。");

        var files = Directory.GetFiles(notes, "*.md", SearchOption.TopDirectoryOnly);
        var backupRoot = Path.Combine(libraryPath, ".migration-backup", $"{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid():N}");
        var changes = new List<(string Source, string Backup)>();
        try
        {
            foreach (var file in files)
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (!Guid.TryParse(id, out _) || LibraryIO.IsLink(file)) continue;

                var bytes = File.ReadAllBytes(file);
                string original;
                try { original = Utf8.GetString(bytes); }
                catch (DecoderFallbackException) { continue; }
                var migrated = Upgrade(id, original);
                if (migrated == null) continue;

                if (LibraryIO.IsLink(backupRoot)) throw new IOException("迁移备份目录不能是链接。");
                Directory.CreateDirectory(backupRoot);
                var backup = Path.Combine(backupRoot, Path.GetFileName(file));
                LibraryIO.AtomicWriteBytes(backup, bytes);
                if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                    throw new IOException("迁移期间检测到笔记已被其他程序修改。");
                LibraryIO.AtomicWrite(file, migrated);
                changes.Add((file, backup));
            }

            return new MigrationResult(files.Length, changes.Count, changes.Count > 0 ? backupRoot : null);
        }
        catch
        {
            foreach (var item in changes.AsEnumerable().Reverse())
                LibraryIO.AtomicWriteBytes(item.Source, File.ReadAllBytes(item.Backup));
            throw;
        }
    }

    private string? Upgrade(string fileId, string text)
    {
        // 仅替换已知字段。未知前言、BOM、正文及 Markdown 的空白均按原样保留。
        var first = text.IndexOf('\n');
        if (first < 0 || text[..first].TrimStart('\uFEFF').TrimEnd('\r') != "---") return null;
        var newline = text[first - 1] == '\r' ? "\r\n" : "\n";
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var header = new StringBuilder(text[..(first + 1)]);
        var cursor = first + 1;
        while (true)
        {
            var end = text.IndexOf('\n', cursor);
            if (end < 0) end = text.Length;
            var line = text[cursor..end].TrimEnd('\r');
            if (line == "---") break;
            if (end == text.Length) return null;
            var colon = line.IndexOf(':');
            var key = colon <= 0 ? string.Empty : line[..colon].Trim().ToLowerInvariant();
            if (key is "id" or "created" or "done" or "pinned" or "device" or "schema" or "updated" or "version" or "deleted")
            {
                if (!fields.TryAdd(key, line[(colon + 1)..].Trim())) return null;
            }

            if (key is not ("device" or "schema"))
                header.Append(text, cursor, end + 1 - cursor);
            cursor = end + 1;
        }

        if (!fileId.Equals(fields.GetValueOrDefault("id"), StringComparison.OrdinalIgnoreCase) ||
            !DateTime.TryParse(fields.GetValueOrDefault("created"), out _) ||
            !bool.TryParse(fields.GetValueOrDefault("done"), out _) ||
            !bool.TryParse(fields.GetValueOrDefault("pinned"), out _)) return null;
        var schema = 1;
        if (fields.TryGetValue("schema", out var raw) && !int.TryParse(raw, out schema)) return null;
        if (schema < 1 || schema > TargetSchemaVersion) return null;
        var anonymous = Guid.TryParse(fields.GetValueOrDefault("device"), out _);
        if (schema == TargetSchemaVersion && anonymous) return null;

        if (!fields.ContainsKey("updated")) header.Append("updated: ").Append(fields["created"]).Append(newline);
        if (!fields.ContainsKey("version")) header.Append("version: 1").Append(newline);
        if (!fields.ContainsKey("deleted")) header.Append("deleted: false").Append(newline);
        header.Append("device: ").Append(anonymous ? fields["device"] : _configService.DeviceId).Append(newline);
        header.Append("schema: ").Append(TargetSchemaVersion).Append(newline);
        return header.Append(text, cursor, text.Length - cursor).ToString();
    }
}

public readonly record struct MigrationResult(int TotalFiles, int MigratedFiles, string? BackupPath);
public readonly record struct MigrationRunSummary(int LibrariesChecked, int TotalFiles, int MigratedFiles);
