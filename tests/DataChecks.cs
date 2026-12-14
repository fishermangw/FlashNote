using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FlashNote.Models;
using FlashNote.Services;
using FlashNote.ViewModels;

internal static class DataChecks
{
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException($"Data check failed: {name}");
    }

    private static async Task RejectAsync(Func<Task> operation, string name)
    {
        try { await operation(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException($"Unexpected success: {name}");
    }

    public static async Task RunAsync(string root)
    {
        var library = Path.Combine(root, "data");
        var db = new DataService(library);
        var notes = Path.Combine(library, "Notes");
        Task<List<NoteModel>> Find(string query = "", string category = "全部") =>
            db.SearchNotesAsync(query, category, null, SortMode.PinnedFirst);

        var externalFile = Path.Combine(notes, "external.md");
        var future = Path.Combine(notes, "future.md");
        File.WriteAllText(externalFile, "---\ntitle: other\n---\nprivate");
        File.WriteAllText(future, "---\nid: future\nschema: 3\n---\nfuture");
        Check(!(await Find()).Any(), "foreign Markdown and newer schemas are not editable");
        await RejectAsync(() => db.DeleteNoteAsync("future"), "future schema delete");
        Check(File.ReadAllText(future).EndsWith("future"), "unknown schema left intact");

        var changes = 0;
        db.NotesChanged += () => changes++;
        var original = new NoteModel { Content = "\n测试 #a，#测试\n正文  \n", TargetDate = DateTime.Today };
        await db.AddNoteAsync(original);
        var file = Path.Combine(notes, original.Id + ".md");
        var initial = File.ReadAllText(file);
        Check(initial.Contains($"device: {LibraryIO.DeviceId}") && original.LibraryPath == db.LibraryPath, "device and library");
        db.InvalidateCache();
        var edit = (await Find("正文 测试", "#A")).Single();
        Check(edit.Content == original.Content && edit.Version == 1 && changes == 1, "Markdown round trip");
        edit.Content = "更新 #abc #测试";
        Check((await Find()).Single().Content == original.Content, "independent copies");
        await db.UpdateNoteAsync(edit);
        Check(edit.Version == 2 && !(await Find("#a")).Any() && (await Find("#测试 更新")).Count == 1, "version + exact tags");
        Check((await Find("", "今天")).Count == 1 && (await db.GetTodayPendingNotesAsync(1)).Count == 1, "today");
        await db.AddNoteAsync(new NoteModel { Content = "明天", TargetDate = DateTime.Today.AddDays(1) });
        await db.AddNoteAsync(new NoteModel { Content = "昨天", TargetDate = DateTime.Today.AddDays(-1) });
        Check((await Find("", "明天")).Single().Content == "明天" && (await Find("", "逾期")).Single().Content == "昨天", "other dates");
        Check(NoteTags.Rename("#a #abc #A", "#a", "新") == "#新 #abc #新", "tag rename");
        var previous = (await db.GetHistoryAsync(edit.Id)).Single();
        Check(File.ReadAllText(previous) == initial, "history copy");
        await RejectAsync(() => db.RestoreHistoryAsync(edit.Id, file), "arbitrary history path");
        await db.RestoreHistoryAsync(edit.Id, previous);
        var restored = (await Find("#a")).Single();
        Check(restored.Version == 3 && restored.Content == original.Content, "history restore");

        await db.DeleteNoteAsync(edit.Id);
        var deleted = (await Find("", "回收站")).Single();
        Check(deleted.Version == 4 && deleted.IsDeleted && !deleted.IsDone && (await Find("", "所有笔记")).Count == 2, "soft deletion");
        Check(!(await db.GetDynamicTagsAsync()).Contains("#a") && !(await db.GetTodayPendingNotesAsync(1)).Any(), "deleted hidden");
        await db.RestoreNoteAsync(edit.Id);
        var active = (await Find("#a")).Single();
        active.IsDone = true;
        await db.UpdateNoteAsync(active);
        await db.DeleteNoteAsync(active.Id);
        await db.RestoreNoteAsync(active.Id);
        Check((await Find("", "归档")).Single().IsDone && (await Find("", "所有笔记")).Count == 3, "restore archived");

        Check((await Find("", "#a")).Single().IsDone, "archived tag visible with full category");
        var stale = (await Find("", "归档")).Single();
        var external = File.ReadAllText(file).Replace("schema: 2", "schema: 2\ncustom: retained");
        File.WriteAllText(file, external);
        stale.Content = "unsaved changes";
        try
        {
            await db.UpdateNoteAsync(stale);
            throw new InvalidOperationException("External change not detected");
        }
        catch (NoteConflictException) { }
        var conflicts = Directory.GetFiles(Path.Combine(library, "conflicts"), "*.md").Select(File.ReadAllText).ToList();
        Check(conflicts.Contains(external) && conflicts.Any(s => s.Contains(stale.Content)) && File.ReadAllText(file) == external, "conflict copies");
        var fresh = (await Find("", "归档")).Single();
        for (var i = 0; i < 22; i++)
        {
            fresh.Content = i.ToString();
            await db.UpdateNoteAsync(fresh);
        }
        var history = await db.GetHistoryAsync(fresh.Id);
        Check(history.Count == 20 && File.ReadAllText(history[0]).TrimEnd().EndsWith("\n20"), "history retention");
        Check(File.ReadAllText(file).Contains("custom: retained"), "unknown metadata");

        var count = changes;
        var blocked = new NoteModel { Id = "blocked", Content = "must not be cached" };
        Directory.CreateDirectory(Path.Combine(notes, "blocked.md"));
        await RejectAsync(() => db.AddNoteAsync(blocked), "failed write");
        await RejectAsync(() => db.DeleteNoteAsync("../unsafe"), "path traversal");
        Check(changes == count && !(await Find("cached")).Any(), "failed save leaves cache and events unchanged");
        var pending = (await Find("明天")).Single();
        File.WriteAllText(Path.Combine(library, ".history", pending.Id), "block history creation");
        pending.Content = "failed edit";
        await RejectAsync(() => db.UpdateNoteAsync(pending), "blocked history creation");
        Check(pending.Version == 1 && changes == count && (await Find("明天")).Single().Version == 1, "edit failure atomicity");
        var outside = Path.Combine(root, "outside.md");
        File.WriteAllText(outside, "untouched");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(notes, "link.md"), outside);
            await RejectAsync(() => db.AddNoteAsync(new NoteModel { Id = "link" }), "linked target");
            Check(File.ReadAllText(outside) == "untouched", "link isolation");
        }

        await LibraryIO.Gate.WaitAsync();
        Task queued;
        try
        {
            queued = db.AddNoteAsync(new NoteModel { Content = "old queue" });
            db.SetLibraryPath(Path.Combine(root, "other"));
        }
        finally { LibraryIO.Gate.Release(); }
        await RejectAsync(() => queued, "switch while queued");
        await RejectAsync(() => db.UpdateNoteAsync(fresh), "wrong library");
        Check(!(await Find()).Any(), "library isolation");
        db.SetLibraryPath(library);
        for (int i = 0; i < 205; i++)
        {
            File.WriteAllText(Path.Combine(notes, $"bulk-{i}.md"), $"---\nid: bulk-{i}\n---\n\nbulk {i}\n");
        }
        db.InvalidateCache();
        Check((await Find("bulk")).Count == 205, "all matches beyond 200");
        var summary = await db.GetPendingScheduleAsync(DateTime.Today);
        Check(summary.Overdue == 1 && summary.Other == 205 && summary.Tomorrow == 1 && summary.Today == 0, "active totals beyond 200");
        await db.AddNoteAsync(new NoteModel { Content = "due", TargetDate = DateTime.Today.AddHours(13) });
        await db.AddNoteAsync(new NoteModel { Content = "day", TargetDate = DateTime.Today });
        summary = await db.GetPendingScheduleAsync(DateTime.Today);
        Check(summary.Today == 2 && summary.Reminders.Single().Content == "due", "notify timed notes only");
        Console.WriteLine("PASS: Markdown, search, soft deletion, history, concurrent edits and library isolation");
    }
}
