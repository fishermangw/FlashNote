using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FlashNote.Services;

public sealed class DataMigrationService
{
    private const int TargetSchemaVersion = 2;
    private readonly ConfigService _configService;

    public DataMigrationService(ConfigService configService)
    {
        _configService = configService;
    }

    public MigrationRunSummary MigrateAllLibraries()
    {
        var totalLibraries = 0;
        var totalFiles = 0;
        var totalMigratedFiles = 0;

        foreach (var library in _configService.Libraries)
        {
            totalLibraries++;
            var result = MigrateLibrary(library.Path);
            totalFiles += result.TotalFiles;
            totalMigratedFiles += result.MigratedFiles;
        }

        return new MigrationRunSummary(totalLibraries, totalFiles, totalMigratedFiles);
    }

    public MigrationResult MigrateLibrary(string libraryPath)
    {
        var notesFolder = Path.Combine(libraryPath, "Notes");
        if (!Directory.Exists(notesFolder))
        {
            return new MigrationResult(0, 0, null);
        }

        var noteFiles = Directory.GetFiles(notesFolder, "*.md", SearchOption.TopDirectoryOnly);
        if (noteFiles.Length == 0)
        {
            return new MigrationResult(0, 0, null);
        }

        var migratedCount = 0;
        var backupRoot = Path.Combine(libraryPath, ".migration-backup", $"{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid():N}");
        var changes = new List<(string Source, string Backup)>();

        try
        {
            foreach (var file in noteFiles)
            {
                var original = File.ReadAllText(file, Encoding.UTF8);
                if (!TryParseFrontMatter(original, out var metadata, out var body))
                {
                    continue;
                }

                var migrated = BuildMigratedDocument(file, metadata, body);
                if (NormalizeLineEndings(original) == NormalizeLineEndings(migrated))
                {
                    continue;
                }

                Directory.CreateDirectory(backupRoot);
                var backupPath = Path.Combine(backupRoot, Path.GetFileName(file));
                File.Copy(file, backupPath, true);

                changes.Add((file, backupPath));
                File.WriteAllText(file, migrated, Encoding.UTF8);
                migratedCount++;
            }

            return new MigrationResult(noteFiles.Length, migratedCount, migratedCount > 0 ? backupRoot : null);
        }
        catch
        {
            Rollback(changes);
            throw;
        }
    }

    private string BuildMigratedDocument(string filePath, Dictionary<string, string> metadata, string body)
    {
        var id = GetValue(metadata, "id", Path.GetFileNameWithoutExtension(filePath));
        var created = ParseDateTime(metadata, "created") ?? File.GetCreationTime(filePath);
        var updated = ParseDateTime(metadata, "updated") ?? created;
        var version = ParseInt(metadata, "version") ?? 1;
        var device = GetValue(metadata, "device", _configService.DeviceId);
        var schema = Math.Max(ParseInt(metadata, "schema") ?? 1, TargetSchemaVersion);

        var deleted = ParseBool(metadata, "deleted") ?? false;
        var pinned = ParseBool(metadata, "pinned") ?? false;
        var done = ParseBool(metadata, "done") ?? false;

        var image = GetValue(metadata, "image", string.Empty);
        var folder = GetValue(metadata, "folder", string.Empty);
        var category = GetValue(metadata, "category", "全部");
        var target = ParseDateTime(metadata, "target");

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"id: {id}");
        sb.AppendLine($"created: {created:o}");
        sb.AppendLine($"updated: {updated:o}");
        sb.AppendLine($"version: {Math.Max(version, 1)}");
        sb.AppendLine($"device: {device}");
        sb.AppendLine($"schema: {schema}");
        sb.AppendLine($"deleted: {deleted.ToString().ToLowerInvariant()}");
        sb.AppendLine($"pinned: {pinned.ToString().ToLowerInvariant()}");
        sb.AppendLine($"done: {done.ToString().ToLowerInvariant()}");

        if (!string.IsNullOrWhiteSpace(image))
        {
            sb.AppendLine($"image: {image}");
        }

        if (!string.IsNullOrWhiteSpace(folder))
        {
            sb.AppendLine($"folder: {folder}");
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            sb.AppendLine($"category: {category}");
        }

        if (target.HasValue)
        {
            sb.AppendLine($"target: {target.Value:o}");
        }

        sb.AppendLine("---");
        sb.Append(body);

        return sb.ToString();
    }

    private static bool TryParseFrontMatter(string content, out Dictionary<string, string> metadata, out string body)
    {
        metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        body = string.Empty;

        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var lines = content.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 3 || lines[0].Trim() != "---")
        {
            return false;
        }

        var endIndex = -1;
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line == "---")
            {
                endIndex = i;
                break;
            }

            var parts = lines[i].Split(new[] { ':' }, 2);
            if (parts.Length != 2)
            {
                continue;
            }

            var key = parts[0].Trim();
            var value = parts[1].Trim();
            if (!string.IsNullOrWhiteSpace(key))
            {
                metadata[key] = value;
            }
        }

        if (endIndex < 0)
        {
            return false;
        }

        body = string.Join(Environment.NewLine, lines.Skip(endIndex + 1));
        return true;
    }

    private static string GetValue(IReadOnlyDictionary<string, string> metadata, string key, string fallback)
    {
        return metadata.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : fallback;
    }

    private static DateTime? ParseDateTime(IReadOnlyDictionary<string, string> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTime.TryParse(raw, out var value) ? value : null;
    }

    private static int? ParseInt(IReadOnlyDictionary<string, string> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return int.TryParse(raw, out var value) ? value : null;
    }

    private static bool? ParseBool(IReadOnlyDictionary<string, string> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return bool.TryParse(raw, out var value) ? value : null;
    }

    private static string NormalizeLineEndings(string input)
    {
        return input.Replace("\r\n", "\n");
    }

    private static void Rollback(IEnumerable<(string Source, string Backup)> changes)
    {
        foreach (var change in changes.Reverse())
        {
            if (!File.Exists(change.Backup))
            {
                continue;
            }

            File.Copy(change.Backup, change.Source, true);
        }
    }
}

public readonly record struct MigrationResult(int TotalFiles, int MigratedFiles, string? BackupPath);
public readonly record struct MigrationRunSummary(int LibrariesChecked, int TotalFiles, int MigratedFiles);
