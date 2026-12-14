using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FlashNote.Models;

namespace FlashNote.Services;

public interface ITagService
{
    Task<List<TagModel>> GetAllTagsAsync();
    TagModel GetTagMetadata(string tagName);
    Task UpdateTagMetadataAsync(TagModel tag);
    Task RenameTagAsync(string oldName, string newName);
    void SetLibraryPath(string libraryPath);
}

public class TagService : ITagService
{
    private readonly IDataService _dataService;
    private volatile string _libraryPath;

    public TagService(IDataService dataService)
    {
        _dataService = dataService;
        _libraryPath = dataService.LibraryPath;
    }

    public void SetLibraryPath(string libraryPath) =>
        _libraryPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryPath));

    private void EnsureCurrent(string library)
    {
        if (_libraryPath != library || _dataService.LibraryPath != library)
            throw new IOException("笔记库已切换，请重新打开标签。");
    }

    // 元数据文件很小，按需读取。切换库不启动后台加载，失败也不会覆盖原有文件。
    private Dictionary<string, TagModel> Read(string library)
    {
        EnsureCurrent(library);
        var path = Path.Combine(library, "tags.json");
        if (LibraryIO.IsLink(path) || Directory.Exists(path))
            throw new IOException("标签文件路径无效。");
        var result = new Dictionary<string, TagModel>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var tags = JsonSerializer.Deserialize<List<TagModel>>(file) ??
            throw new InvalidDataException("标签文件格式无效。");
        foreach (var tag in tags)
        {
            if (tag == null || string.IsNullOrWhiteSpace(tag.Name))
                throw new InvalidDataException("标签文件中存在无效的标签。");
            tag.LibraryPath = library;
            result[tag.Name] = tag;
        }
        return result;
    }

    public async Task<List<TagModel>> GetAllTagsAsync()
    {
        var library = _libraryPath;
        var names = await _dataService.GetDynamicTagsAsync();
        var metadata = Read(library);
        return names.Select(t => Lookup(metadata, library, t))
            .OrderByDescending(t => t.IsPinned).ThenBy(t => t.Name).ToList();
    }

    private static TagModel Lookup(Dictionary<string, TagModel> tags, string library, string tag)
    {
        var name = tag.TrimStart('#');
        return tags.TryGetValue(name, out var value) ? value : new TagModel { Name = name, LibraryPath = library };
    }

    public TagModel GetTagMetadata(string tagName)
    {
        var library = _libraryPath;
        return Lookup(Read(library), library, tagName);
    }

    private async Task SaveAsync(string library, Action<Dictionary<string, TagModel>> update)
    {
        await LibraryIO.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var tags = Read(library);
            update(tags);
            LibraryIO.AtomicWrite(Path.Combine(library, "tags.json"), JsonSerializer.Serialize(tags.Values));
        }
        finally { LibraryIO.Gate.Release(); }
    }

    private static string ValidateName(string raw)
    {
        var tag = "#" + raw.TrimStart('#');
        if (NoteTags.Extract(tag).FirstOrDefault() != tag)
            throw new ArgumentException("标签名称无效。");
        return tag[1..];
    }

    public Task UpdateTagMetadataAsync(TagModel tag)
    {
        var library = tag.LibraryPath ?? _libraryPath;
        var name = ValidateName(tag.Name);
        var copy = new TagModel { Name = name, Color = tag.Color, IsPinned = tag.IsPinned };
        return SaveAsync(library, tags => tags[name] = copy);
    }

    public async Task RenameTagAsync(string oldName, string newName)
    {
        oldName = ValidateName(oldName);
        newName = ValidateName(newName);
        if (oldName == newName) return;
        var library = _libraryPath;
        var hasMetadata = Read(library).ContainsKey(oldName);

        // DataService 负责每条笔记的互斥、冲突检查和历史记录，此处不能嵌套获取同一把锁。
        var notes = await _dataService.SearchNotesAsync("#" + oldName, "所有笔记", null, ViewModels.SortMode.CreatedDate);
        foreach (var note in notes)
        {
            EnsureCurrent(library);
            note.Content = NoteTags.Rename(note.Content, oldName, newName);
            await _dataService.UpdateNoteAsync(note);
        }

        if (!hasMetadata) return;
        await SaveAsync(library, tags =>
        {
            if (!tags.Remove(oldName, out var oldTag)) return;
            oldTag.Name = newName;
            tags.TryAdd(newName, oldTag);
        });
    }
}
