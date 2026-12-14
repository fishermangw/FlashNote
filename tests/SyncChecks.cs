using System.Diagnostics;
using System.Text.Json;
using FlashNote.Models;
using FlashNote.Services;

internal static class SyncChecks
{
    public static async Task RunAsync(string root)
    {
        static void Check(bool value, string error)
        {
            if (!value) throw new Exception(error);
        }

        var config = new ConfigService(Path.Combine(root, "config"), Path.Combine(root, "unused"));
        var service = new SyncService(config, new AuthService());
        Check(!(await service.ManualSyncAsync()).Success, "No authorization must block sync before authentication");
        foreach (var url in new[] { "https://gitee.com/other/data", "https://foo@gitee.com/demo/data",
                     "https://gitee.com/demo/data?x=y", "http://gitee.com/demo/data" })
            Check(!SyncService.ValidateSettings("demo", url, "data", "main", out _), "Rejected invalid repository");
        foreach (var branch in new[] { "-bad", "main --option", "../other", "x.lock", "team//main" })
            Check(!SyncService.ValidateSettings("demo", "", "data", branch, out _), "Rejected invalid branch");
        Check(SyncService.ValidateSettings("demo", "https://gitee.com/demo/data.git", "", "main", out _),
            "Valid personal repository");

        bool Private(string json) =>
            SyncService.IsPrivateRepository(JsonSerializer.Deserialize<JsonElement>(json), "demo", "data");
        Check(Private("""{"owner":{"login":"demo"},"path":"data","private":true}""") &&
            !Private("""{"owner":{"login":"someone"},"path":"data","private":true}""") &&
            !Private("""{"owner":{"login":"demo"},"path":"data","private":false}""") &&
            !Private("""{"owner":{"login":"demo"},"path":"data"}"""), "Private repository ownership");

        var libraryId = Guid.NewGuid().ToString();
        LibraryInfo Library(string folder)
        {
            var path = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            File.WriteAllText(Path.Combine(path, ".flashnote-id"), libraryId);
            return new LibraryInfo { Id = libraryId, Name = "笔记", Path = path, SyncEnabled = true };
        }
        var a = Library("a");
        var b = Library("b");
        var cloud = Path.Combine(root, "cloud");
        string Local(LibraryInfo lib) => Path.Combine(lib.Path, "Notes", "demo.md");
        var remote = Path.Combine(cloud, libraryId, "notes", "demo.md");
        string Note(string body) => "---\nid: demo\nfolder: private-folder\ndevice: private-device\n---\n\n" +
            body + "\n![photo](../images/pic.png)\n";
        SyncFiles Batch() => new(config.ConfigDirectory, "example", "main");
        SyncFiles Merge(LibraryInfo lib)
        {
            var batch = Batch();
            batch.Merge([lib], cloud);
            batch.SaveState();
            return batch;
        }

        Directory.CreateDirectory(Path.Combine(a.Path, "Notes"));
        Directory.CreateDirectory(Path.Combine(a.Path, "images"));
        File.WriteAllBytes(Path.Combine(a.Path, "images", "pic.png"), [1, 2, 3, 4]);
        File.WriteAllText(Local(a), Note("first"));
        File.WriteAllText(Path.Combine(a.Path, "tags.json"), """[{"Name":"work"}]""");
        a.SyncEnabled = false;
        Merge(a);
        Check(!Directory.Exists(cloud), "Unselected library was uploaded");
        a.SyncEnabled = true;
        Check(Merge(a).Conflicts == 0 && !File.ReadAllText(remote).Contains("private-"), "Portable note");
        Check(SyncFiles.ListLibraries(cloud).Single() == new CloudLibrary(libraryId, "笔记"), "Library identity");
        Check(Merge(b).LocalChanged && File.ReadAllText(Local(b)).Contains("first") &&
            File.ReadAllBytes(Path.Combine(b.Path, "images", "pic.png")).SequenceEqual(new byte[] { 1, 2, 3, 4 }) &&
            File.ReadAllText(Path.Combine(b.Path, "tags.json")).Contains("work"), "Restore notes, images and tags");

        File.Move(Local(b), Path.Combine(b.Path, "moved.md"));
        Check(Merge(b).LocalChanged && File.ReadAllText(Local(b)).Contains("first") &&
            File.ReadAllText(remote).Contains("first"), "Missing local file restored without truncating cloud");

        File.WriteAllText(Local(b), Note("second"));
        Check(Merge(b).Conflicts == 0 && Merge(a).Conflicts == 0 &&
            File.ReadAllText(Local(a)).Contains("private-folder") && File.ReadAllText(Local(a)).Contains("second"),
            "One-sided edit keeps local metadata without conflict");
        Check((await new DataService(a.Path).GetHistoryAsync("demo")).Count == 1, "Sync pull retained prior version");
        File.WriteAllText(Local(a), Note("A"));
        File.WriteAllText(Local(b), Note("B"));
        Merge(a);
        Check(Merge(b).Conflicts == 1 && File.ReadAllText(Local(b)) == Note("B") &&
            File.ReadAllText(remote).Contains("\nA\n"), "Divergence must not overwrite either original");
        var conflict = Batch().ListConflicts(b).Single();
        File.WriteAllText(Local(b), Note("changed while previewing"));
        try { Batch().Resolve(b, conflict, true); throw new Exception("Stale resolution accepted"); }
        catch (InvalidOperationException) { }
        Batch().Resolve(b, Batch().ListConflicts(b).Single(), keepRemote: true);
        Check(File.ReadAllText(Local(b)).Contains("\nA\n") && Merge(b).Conflicts == 0, "Use cloud version");

        var c = Library("c");
        Directory.CreateDirectory(Path.Combine(c.Path, "Notes"));
        File.WriteAllText(Local(c), Note("C"));
        Check(Merge(c).Conflicts == 1, "Unknown baseline must not overwrite local notes");
        Batch().Resolve(c, Batch().ListConflicts(c).Single(), keepRemote: false);
        Check(Merge(c).Conflicts == 0 && File.ReadAllText(remote).Contains("\nC\n"), "Keep local version");
        var marker = Path.Combine(c.Path, ".flashnote-id");
        File.WriteAllText(marker, Guid.NewGuid().ToString());
        try { Merge(c); throw new Exception("Mismatched library marker accepted"); }
        catch (InvalidOperationException) { }
        File.WriteAllText(marker, libraryId);
        File.WriteAllText(remote, "---\nid: ../unsafe\n---\ninvalid");
        try { Merge(c); throw new Exception("Unsafe note id accepted"); }
        catch (InvalidDataException) { }
        Check(File.ReadAllText(Local(c)) == Note("C"), "Unsafe cloud data must not replace notes");
        Console.WriteLine("PASS: sync authorization, identity, privacy, attachments, conflicts and path checks");
        await CheckGitAsync(root);
    }

    private static async Task CheckGitAsync(string root)
    {
        // The tests use an isolated local bare repository, with no real credentials or remote hosts.
        var bare = Directory.CreateDirectory(Path.Combine(root, "offline.git")).FullName;
        async Task<string> Seed(params string[] args)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = bare, RedirectStandardInput = true, RedirectStandardOutput = true,
                UseShellExecute = false
            };
            foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(bare, "no-global-config");
            foreach (var arg in new[] { "-c", "user.name=Test", "-c", "user.email=test@localhost" }.Concat(args))
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new Exception("Failed to seed local repository");
            return output.Trim();
        }

        await Seed("init", "--quiet", "--bare", "--template=", "--initial-branch=main");
        var tree = await Seed("mktree");
        var first = await Seed("commit-tree", tree, "-m", "initial");
        await Seed("update-ref", "refs/heads/main", first);

        async Task<SyncGit> Checkout(string name)
        {
            var git = new SyncGit(Path.Combine(root, name), bare, "main", "demo", string.Empty);
            await git.PrepareAsync();
            Directory.CreateDirectory(Path.Combine(root, name, "sync"));
            return git;
        }
        var current = await Checkout("current");
        var stale = await Checkout("stale");
        File.WriteAllText(Path.Combine(root, "current", "sync", "one.md"), "first");
        File.WriteAllText(Path.Combine(root, "stale", "sync", "two.md"), "second");
        await current.PublishAsync("sync");
        try { await stale.PublishAsync("sync"); throw new Exception("Stale push reported success"); }
        catch (InvalidOperationException) { }
        try { await stale.PublishAsync("sync"); throw new Exception("Clean but unpushed commit reported success"); }
        catch (InvalidOperationException) { }
        var retry = await Checkout("retry");
        File.WriteAllText(Path.Combine(root, "retry", "sync", "two.md"), "second");
        await retry.PublishAsync("sync");
        var revoked = await Checkout("revoked");
        File.WriteAllText(Path.Combine(root, "revoked", "sync", "private.md"), "revoked");
        try
        {
            await revoked.PublishAsync("sync", () => throw new OperationCanceledException());
            throw new Exception("Revocation did not block publication");
        }
        catch (OperationCanceledException) { }
        await Checkout("verify");
        if (Directory.GetFiles(Path.Combine(root, "verify", "sync"), "*.md").Length != 2)
            throw new Exception("Retry lost a concurrent edit");

        // Git object files can be marked read-only on Windows.
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            if (file.IsReadOnly) file.IsReadOnly = false;
        Console.WriteLine("PASS: local Git push, stale push rejection, unpushed commit detection and retry");
    }
}
