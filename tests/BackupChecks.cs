using System.IO.Compression;
using System.Text.Json.Nodes;
using FlashNote.Services;
using FlashNote.Models;
using FlashNote.ViewModels;

internal static class BackupChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("Backup check failed: " + reason);
    }

    private static void Reject(Action run)
    {
        try { run(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) { return; }
        throw new InvalidOperationException("Operation should have been rejected");
    }

    public static async Task RunAsync(string root)
    {
        var configDirectory = Path.Combine(root, "profile");
        var configPath = Path.Combine(configDirectory, "config.json");
        var library = Path.Combine(root, "local");
        var config = new ConfigService(configDirectory, library);
        config.LoadConfig();
        Check(!config.EnableReminders && !config.AutoBackup && !config.SubmitOnDate && !config.InheritTag &&
            config.Hotkey == "Shift+Space", "safe defaults");
        var db = new DataService(library);
        var tags = new TagService(db);
        var manager = new LibraryManager(config, db, tags);
        manager.Initialize();
        var local = manager.CurrentLibrary!;
        Check(File.ReadAllText(Path.Combine(library, ".flashnote-id")) == local.Id && !local.SyncEnabled,
            "initial library marker");
        var probe = Path.Combine(library, ".test");
        File.WriteAllText(probe, "original");
        Check(manager.ValidateLibraryPath(library, out _) && File.ReadAllText(probe) == "original", "probe collision");
        Reject(() => manager.OpenLibrary("duplicate", Path.Combine(library, ".")));
        var second = manager.CreateLibrary("second", Path.Combine(root, "second"));
        Check(!Directory.Exists(Path.Combine(second.Path, "flashnote.db")), "no fake SQLite directory");
        manager.RemoveLibrary(second.Id);
        Check(manager.OpenLibrary("reopened", second.Path).Id == second.Id, "reopen ID stability");
        var cloud = manager.CreateLibrary("cloud", Path.Combine(root, "cloud"), Guid.NewGuid().ToString());
        Check(cloud.SyncEnabled && !second.SyncEnabled, "per-library consent");
        var backupPath = configPath + ".bak";
        File.Delete(backupPath);
        Directory.CreateDirectory(backupPath);
        Reject(() => manager.SwitchLibrary(second.Id));
        Check(config.CurrentLibraryId == local.Id && db.LibraryPath == local.Path, "failed switch rollback");
        Directory.Delete(backupPath);
        manager.SwitchLibrary(second.Id);
        manager.SwitchLibrary(local.Id);
        Check(db.LibraryPath == library, "switch back");

        var oldConfig = JsonNode.Parse(File.ReadAllText(configPath))!;
        oldConfig["Account"]!["TokenHint"] = "legacy";
        oldConfig["DeviceId"] = "legacy";
        oldConfig["SyncRepositoryUrl"] = "https://legacy@gitee.com/example/repo.git?legacy";
        oldConfig["SyncEnabled"] = true;
        oldConfig["AutoSync"] = true;
        oldConfig["SyncRepositoryName"] = "flashnote-sync";
        foreach (var path in new[] { configPath, backupPath }) File.WriteAllText(path, oldConfig.ToJsonString());
        config.LoadConfig();
        Check(!config.SyncEnabled && !config.AutoSync && !config.Libraries.Any(l => l.SyncEnabled) &&
            config.SyncRepositoryName == "flashnote-sync" && !File.ReadAllText(configPath).Contains("legacy") &&
            !File.ReadAllText(backupPath).Contains("legacy"), "configuration sanitization");
        config.Account.UserId = "prior-user";
        config.SaveConfig();
        config.Account.UserId = "";
        config.SaveConfig(scrubBackup: true);
        Check(!File.ReadAllText(backupPath).Contains("prior-user"), "sign-out backup");
        File.WriteAllText(configPath, "{");
        config.LoadConfig();
        Check(config.CurrentLibraryId == local.Id && JsonNode.Parse(File.ReadAllText(configPath)) != null, "config recovery");

        var id = Guid.NewGuid().ToString();
        var note = Path.Combine(library, "Notes", id + ".md");
        const string body = "---\r\n\r\n原文  \r\n\r\n";
        var source = $"---\r\nid: {id}\r\ncreated: 2026-03-01T12:00:00\r\ndone: false\r\npinned: true\r\ncustom: value\r\n" + body;
        await File.WriteAllTextAsync(note, source);
        var unrelated = Path.Combine(library, "Notes", $"{Guid.NewGuid()}.md");
        const string other = "---\ntitle: other\n---\n";
        File.WriteAllText(unrelated, other);
        var migrator = new DataMigrationService(config);
        var result = migrator.MigrateLibrary(library);
        var updated = File.ReadAllText(note);
        Check(result.MigratedFiles == 1 && File.ReadAllText(Path.Combine(result.BackupPath!, id + ".md")) == source &&
            updated.Contains("custom: value") && updated.Contains("device: " + LibraryIO.DeviceId) && updated.EndsWith(body) &&
            File.ReadAllText(unrelated) == other && migrator.MigrateLibrary(library).MigratedFiles == 0, "lossless migration");
        File.Delete(unrelated);
        File.WriteAllText(Path.Combine(library, "auth.token"), "excluded");
        File.WriteAllText(Path.Combine(library, "tags.json"), "[]");
        File.WriteAllBytes(Path.Combine(library, "images", "image.png"), [1, 2, 3]);
        var zip = Path.Combine(root, "backup.zip");
        BackupService.Export(library, zip);
        using (var archive = ZipFile.OpenRead(zip))
            Check(archive.Entries.Count == 3, "exclude config, credentials, history and migration backups");
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(library, "Notes", "linked.md");
            File.CreateSymbolicLink(link, configPath);
            Reject(() => BackupService.Export(library, zip));
            File.Delete(link);
        }
        var restored = Path.Combine(root, "restored");
        BackupService.Restore(zip, restored);
        Check(File.ReadAllText(Path.Combine(restored, "Notes", id + ".md")) == updated &&
            File.ReadAllText(Path.Combine(restored, "tags.json")) == "[]" &&
            File.ReadAllBytes(Path.Combine(restored, "images", "image.png")).Length == 3 &&
            manager.OpenLibrary("restored", restored).Id != local.Id, "restore independent copy");
        Reject(() => BackupService.Restore(zip, restored));

        BackupService.Daily(library);
        var daily = Path.Combine(library, ".backups");
        var expired = Path.Combine(daily, "FlashNote-2001-01-01.zip");
        File.WriteAllText(expired, "old");
        File.WriteAllText(Path.Combine(daily, "unrelated.zip"), "preserve");
        BackupService.Daily(library);
        Check(!File.Exists(expired) && Directory.GetFiles(daily).Length == 2, "daily retention");

        var bad = Path.Combine(root, "unsafe.zip");
        var destination = Path.Combine(root, "not-created");
        foreach (var name in new[] { "Notes/../../out.md", @"Notes/..\out.md", "Notes/CON.md",
                     "images/file:stream.png", "auth.token", "Notes/DUPLICATE.md", "images/link.png" })
        {
            using (var archive = ZipFile.Open(bad, ZipArchiveMode.Create))
            {
                archive.CreateEntry("Notes/duplicate.md");
                var entry = archive.CreateEntry(name);
                if (name == "images/link.png") entry.ExternalAttributes = unchecked((int)0xA1FF0000);
            }
            Reject(() => BackupService.Restore(bad, destination));
            Check(!Directory.Exists(destination), "no partial restore");
            File.Delete(bad);
        }
        using (var archive = ZipFile.Open(bad, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("Notes/test.md", CompressionLevel.NoCompression);
            using var output = entry.Open();
            output.Write("intact"u8);
        }
        var bytes = File.ReadAllBytes(bad);
        bytes[bytes.AsSpan().IndexOf("intact"u8)] ^= 1;
        File.WriteAllBytes(bad, bytes);
        Reject(() => BackupService.Restore(bad, destination));
        Check(!Directory.Exists(destination), "reject a damaged ZIP payload");

        var oldTag = tags.GetTagMetadata("#old");
        oldTag.IsPinned = true;
        await tags.UpdateTagMetadataAsync(oldTag);
        await db.AddNoteAsync(new NoteModel { Content = "#old #older" });
        await db.AddNoteAsync(new NoteModel { Content = "#OLD", IsDone = true });
        await tags.RenameTagAsync("#old", "标签");
        Check((await db.SearchNotesAsync("#标签", "所有笔记", null, SortMode.CreatedDate)).Count == 2 &&
            (await tags.GetAllTagsAsync()).Any(t => t.Name == "older") && tags.GetTagMetadata("#标签").IsPinned,
            "rename exact active and archived tags");
        manager.SwitchLibrary(second.Id);
        try
        {
            await tags.UpdateTagMetadataAsync(oldTag);
            throw new Exception("stale tag saved");
        }
        catch (IOException) { }
        var tagPath = Path.Combine(second.Path, "tags.json");
        Check(!File.Exists(tagPath), "stale tags cannot cross libraries");
        Directory.CreateDirectory(tagPath);
        try
        {
            await tags.UpdateTagMetadataAsync(new TagModel { Name = "blocked" });
            throw new Exception("tag save failure not reported");
        }
        catch (IOException) { }
        Console.WriteLine("PASS: libraries, migration, configuration privacy, ZIP safety, retention and tags");
    }
}
