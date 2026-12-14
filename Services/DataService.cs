using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FlashNote.Models;
using FlashNote.ViewModels;

namespace FlashNote.Services;

public sealed class NoteConflictException : IOException
{
    internal NoteConflictException()
        : base("笔记已被修改或移走，未覆盖原文件。请在当前笔记库的 conflicts 目录查看副本。") { }
}

public class DataService : IDataService
{
    // 切库时整体替换状态。正在进行的操作只持有原库的路径和缓存。
    private sealed class Library
    {
        public Library(string root) => Root = root;
        public string Root { get; }
        public string Notes => Path.Combine(Root, "Notes");
        public Dictionary<string, NoteModel>? Cache { get; set; }
    }

    private static readonly StringComparer Paths =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private Library _library = null!;
    public string LibraryPath => Volatile.Read(ref _library).Root;
    public event Action? NotesChanged;

    public DataService() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlashNote")) { }

    public DataService(string libraryPath) => SetLibraryPath(libraryPath);

    public void SetLibraryPath(string libraryPath)
    {
        if (string.IsNullOrWhiteSpace(libraryPath)) throw new IOException("笔记库路径不能为空。");
        var next = new Library(Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryPath)));
        RejectLink(next.Root);
        RejectLink(next.Notes);
        Directory.CreateDirectory(next.Notes);
        Volatile.Write(ref _library, next);
    }

    public void InvalidateCache()
    {
        var current = Volatile.Read(ref _library);
        Interlocked.CompareExchange(ref _library, new Library(current.Root), current);
    }

    private static void RejectLink(string path)
    {
        if (LibraryIO.IsLink(path)) throw new IOException("出于安全考虑，无法读写链接文件或目录。");
    }

    private static void VerifyId(string id)
    {
        if (!LibraryIO.IsSafeName(id)) throw new IOException("笔记编号无效。");
    }

    private Task<T> WithLibraryAsync<T>(Func<Library, T> operation)
    {
        var requested = Volatile.Read(ref _library);
        return Task.Run(async () =>
        {
            await LibraryIO.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var current = Volatile.Read(ref _library);
                if (!Paths.Equals(current.Root, requested.Root)) throw new IOException("笔记库已切换，请重新打开笔记。");
                RejectLink(current.Root);
                RejectLink(current.Notes);
                return operation(current);
            }
            finally
            {
                LibraryIO.Gate.Release();
            }
        });
    }

    // 按文件逐个读取，避免大库同时打开数千个文件。缓存中的对象发布后不再原地修改。
    private Task<List<NoteModel>> SnapshotAsync() => WithLibraryAsync(library =>
    {
        if (library.Cache == null)
        {
            var notes = new Dictionary<string, NoteModel>(Paths);
            foreach (var path in Directory.EnumerateFiles(library.Notes, "*.md"))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (!LibraryIO.IsSafeName(id) || LibraryIO.IsLink(path)) continue;
                try
                {
                    var note = NoteDocument.Parse(File.ReadAllBytes(path), library.Root, id);
                    if (note != null) notes.Add(id, note);
                }
                catch (DecoderFallbackException) { Debug.WriteLine("跳过非 UTF-8 笔记。"); }
                catch (FileNotFoundException) { /* 其他程序已移走此文件。 */ }
            }
            library.Cache = notes;
        }
        return library.Cache.Values.ToList();
    });

    public Task AddNoteAsync(NoteModel note) => SaveAsync(note, Change.Add);
    public Task UpdateNoteAsync(NoteModel note) => SaveAsync(note, Change.Edit);
    public Task DeleteNoteAsync(string id) => SaveAsync(new NoteModel { Id = id }, Change.Delete);
    public Task RestoreNoteAsync(string id) => SaveAsync(new NoteModel { Id = id }, Change.Restore);
    public Task RestoreHistoryAsync(string id, string path) =>
        SaveAsync(new NoteModel { Id = id }, Change.History, path);

    private enum Change { Add, Edit, Delete, Restore, History }

    private async Task SaveAsync(NoteModel input, Change change, string? history = null)
    {
        var draft = input.Copy();
        if (change == Change.Add && string.IsNullOrWhiteSpace(draft.Id))
            draft.Id = Guid.NewGuid().ToString();
        VerifyId(draft.Id);

        var saved = await WithLibraryAsync(library => Save(library, draft, change, history));
        if (change is Change.Add or Change.Edit)
        {
            // 只回填成功落盘的版本信息，保留异步保存期间用户继续输入的正文。
            input.Id = saved.Id;
            input.SourceId = saved.SourceId;
            input.LibraryPath = saved.LibraryPath;
            input.DiskHash = saved.DiskHash;
            input.CreatedAt = saved.CreatedAt;
            input.Version = saved.Version;
            input.UpdatedAt = saved.UpdatedAt;
            input.DeviceId = saved.DeviceId;
            input.SchemaVersion = saved.SchemaVersion;
            input.IsDeleted = saved.IsDeleted;
        }
        try { NotesChanged?.Invoke(); }
        catch (Exception ex) { Debug.WriteLine($"笔记变更通知失败，{ex.GetType().Name}"); }
    }

    private static NoteModel Save(Library library, NoteModel draft, Change change, string? history)
    {
        if (draft.LibraryPath.Length != 0 && !Paths.Equals(draft.LibraryPath, library.Root))
            throw new IOException("笔记属于另一个笔记库，请切回原库再保存。");
        if (change == Change.Edit && (draft.SourceId != draft.Id || draft.DiskHash.Length == 0))
            throw new IOException("无法确认原始笔记，请重新打开。");

        var id = draft.Id;
        var path = Path.Combine(library.Notes, id + ".md");
        RejectLink(path);
        var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (change == Change.Add)
        {
            if (bytes != null || draft.SourceId.Length != 0)
                throw new IOException("同一编号的笔记已存在，不能重复添加。");
            draft.IsDeleted = false;
            draft.Version = 1;
            if (draft.CreatedAt == default) draft.CreatedAt = DateTime.Now;
        }
        else
        {
            if (change == Change.Edit && (bytes == null || draft.DiskHash != NoteDocument.Hash(bytes)))
                throw Conflict(library, draft, path);
            if (bytes == null) throw new IOException("未找到原始笔记。");
            var current = NoteDocument.Parse(bytes, library.Root, id)
                ?? throw new IOException("原始笔记格式有误，已取消保存。");
            switch (change)
            {
                case Change.Edit:
                    if (draft.Version != current.Version || current.IsDeleted)
                        throw Conflict(library, draft, path);
                    draft.IsDeleted = false;
                    break;
                case Change.History:
                    if (history == null || !HistoryFiles(library, id).Contains(history))
                        throw new IOException("历史版本不存在或不属于这条笔记。");
                    draft = NoteDocument.Parse(File.ReadAllBytes(history), library.Root, id)
                        ?? throw new IOException("历史版本格式有误。");
                    draft.IsDeleted = false;
                    break;
                default:
                    draft = current;
                    draft.IsDeleted = change == Change.Delete;
                    break;
            }
            if (current.Version == int.MaxValue) throw new IOException("笔记版本号超出范围。");
            draft.Version = current.Version + 1;
        }

        draft.SourceId = id;
        draft.LibraryPath = library.Root;
        draft.UpdatedAt = DateTime.Now;
        draft.SchemaVersion = Math.Max(2, draft.SchemaVersion);
        draft.DeviceId = LibraryIO.DeviceId;
        var document = Utf8.GetBytes(NoteDocument.Format(draft));
        if (bytes != null)
        {
            SaveHistory(library.Root, id, bytes);
            RejectLink(path);
            if (!File.Exists(path) || !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
                throw Conflict(library, draft, path);
        }

        LibraryIO.AtomicWriteBytes(path, document);
        draft.DiskHash = NoteDocument.Hash(document);
        if (library.Cache != null) library.Cache[id] = draft;
        return draft;
    }

    // 调用者持有 LibraryIO.Gate。本地编辑和同步覆盖共用同一历史记录。
    internal static void SaveHistory(string libraryPath, string id, byte[] content)
    {
        VerifyId(id);
        var library = new Library(libraryPath);
        var dir = HistoryDirectory(library, id);
        Directory.CreateDirectory(dir);
        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff", CultureInfo.InvariantCulture);
        var backup = Path.Combine(dir, $"{timestamp}-{Guid.NewGuid():N}.md");
        LibraryIO.AtomicWriteBytes(backup, content);
        PruneHistory(library, id);
    }

    private static NoteConflictException Conflict(Library library, NoteModel draft, string original)
    {
        library.Cache = null;
        var dir = Path.Combine(library.Root, "conflicts");
        RejectLink(dir);
        Directory.CreateDirectory(dir);
        var prefix = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}");
        LibraryIO.AtomicWrite(prefix + "-draft.md", NoteDocument.Format(draft));
        if (File.Exists(original)) LibraryIO.AtomicWriteBytes(prefix + "-disk.md", File.ReadAllBytes(original));
        return new NoteConflictException();
    }

    public Task<List<string>> GetHistoryAsync(string id)
    {
        VerifyId(id);
        return WithLibraryAsync(library => HistoryFiles(library, id));
    }

    private static string HistoryDirectory(Library library, string id)
    {
        var root = Path.Combine(library.Root, ".history");
        RejectLink(root);
        var dir = Path.Combine(root, id);
        RejectLink(dir);
        return dir;
    }

    private static List<string> HistoryFiles(Library library, string id)
    {
        var dir = HistoryDirectory(library, id);
        if (!Directory.Exists(dir)) return new List<string>();
        return Directory.EnumerateFiles(dir, "*.md")
            .Where(path => Regex.IsMatch(Path.GetFileName(path), @"^[0-9]{21}-[a-f0-9]{32}\.md$") && !LibraryIO.IsLink(path))
            .OrderByDescending(path => path, StringComparer.Ordinal).ToList();
    }

    private static void PruneHistory(Library library, string id)
    {
        // 正文已经成功落盘，清理旧版本失败不能让编辑器误以为需要重新提交。
        try
        {
            foreach (var path in HistoryFiles(library, id).Skip(20)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine("清理历史版本失败。");
        }
    }

    public async Task<List<NoteModel>> SearchNotesAsync(string keyword, string category, DateTime? filterDate, SortMode sortMode)
    {
        var notes = await SnapshotAsync().ConfigureAwait(false);
        var today = DateTime.Today;
        IEnumerable<NoteModel> query = notes.Where(n => n.IsDeleted == (category == "回收站"));
        if (category is not ("回收站" or "所有笔记") && !category.StartsWith('#'))
            query = query.Where(n => n.IsDone == (category == "归档"));
        query = category switch
        {
            "全部" or "归档" or "回收站" or "所有笔记" or "" => query,
            "今天" => query.Where(n => n.TargetDate?.Date == today),
            "明天" => query.Where(n => n.TargetDate?.Date == today.AddDays(1)),
            "逾期" => query.Where(n => n.TargetDate?.Date < today),
            _ => query.Where(n => HasTag(n, category))
        };
        if (filterDate.HasValue) query = query.Where(n => n.TargetDate?.Date == filterDate.Value.Date);
        var terms = keyword.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length != 0)
        {
            query = query.Where(n => terms.All(term => term.StartsWith('#')
                ? HasTag(n, term)
                : n.Content.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || n.ImageName.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        query = sortMode switch
        {
            SortMode.TargetDate => query.OrderBy(n => n.TargetDate ?? DateTime.MaxValue)
                .ThenByDescending(n => n.IsPinned).ThenByDescending(n => n.CreatedAt),
            SortMode.CreatedDate => query.OrderByDescending(n => n.CreatedAt),
            _ => query.OrderByDescending(n => n.IsPinned)
                .ThenBy(n => n.TargetDate ?? DateTime.MaxValue).ThenByDescending(n => n.CreatedAt)
        };
        return query.Select(n => n.Copy()).ToList();
    }

    private static bool HasTag(NoteModel note, string tag) =>
        NoteTags.Extract(note.Content).Contains("#" + tag.TrimStart('#'), StringComparer.OrdinalIgnoreCase);

    // The dock needs counts and only today's timed notes. Avoid sorting and cloning the entire library.
    public async Task<PendingSchedule> GetPendingScheduleAsync(DateTime today)
    {
        var notes = await SnapshotAsync().ConfigureAwait(false);
        today = today.Date;
        DateTime tomorrow = today.AddDays(1);
        int late = 0, due = 0, next = 0, other = 0;
        List<NoteModel> reminders = [];
        foreach (var note in notes)
        {
            if (note.IsDeleted || note.IsDone) continue;
            if (note.TargetDate is not DateTime target) other++;
            else if (target < today) late++;
            else if (target < tomorrow)
            {
                due++;
                if (target.TimeOfDay != TimeSpan.Zero) reminders.Add(note.Copy());
            }
            else if (target.Date == tomorrow) next++;
            else other++;
        }
        return new PendingSchedule(late, due, next, other, reminders);
    }

    public async Task<List<NoteModel>> GetTodayPendingNotesAsync(int limit)
    {
        var notes = await SnapshotAsync().ConfigureAwait(false);
        return notes.Where(n => !n.IsDeleted && !n.IsDone && n.TargetDate?.Date == DateTime.Today)
            .OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.CreatedAt)
            .Take(limit).Select(n => n.Copy()).ToList();
    }

    public async Task<List<string>> GetDynamicTagsAsync()
    {
        var notes = await SnapshotAsync().ConfigureAwait(false);
        return notes.Where(n => !n.IsDeleted).SelectMany(n => NoteTags.Extract(n.Content))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t).ToList();
    }
}
