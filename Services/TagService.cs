using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FlashNote.Models;

namespace FlashNote.Services;

public interface ITagService
{
    /// <summary>
    /// 获取所有已知标签及其元数据
    /// </summary>
    Task<List<TagModel>> GetAllTagsAsync();

    /// <summary>
    /// 获取特定标签的元数据，如果不存在则返回默认值
    /// </summary>
    TagModel GetTagMetadata(string tagName);

    /// <summary>
    /// 保存或更新标签元数据
    /// </summary>
    Task UpdateTagMetadataAsync(TagModel tag);

    /// <summary>
    /// 重命名标签（会触发所有笔记内容的更新）
    /// </summary>
    Task RenameTagAsync(string oldName, string newName);

    /// <summary>
    /// 设置库路径（用于加载 tags.json）
    /// </summary>
    void SetLibraryPath(string libraryPath);
}

public class TagService : ITagService
{
    private readonly IDataService _dataService;
    private string _tagsFilePath = "";
    private ConcurrentDictionary<string, TagModel> _tagMetadata = new();

    public TagService(IDataService dataService)
    {
        _dataService = dataService;
    }

    public void SetLibraryPath(string libraryPath)
    {
        _tagsFilePath = Path.Combine(libraryPath, "tags.json");
        _tagMetadata.Clear();
        // Fire and forget load, or caller must wait. Logic simplified for now.
        _ = LoadTagsAsync(); 
    }

    private async Task LoadTagsAsync()
    {
        if (!File.Exists(_tagsFilePath)) return;

        try
        {
            var json = await File.ReadAllTextAsync(_tagsFilePath);
            var tags = JsonSerializer.Deserialize<List<TagModel>>(json);
            if (tags != null)
            {
                foreach (var tag in tags)
                {
                    _tagMetadata[tag.Name] = tag;
                }
            }
        }
        catch 
        { 
            // Ignore load errors for now
        }
    }

    private async Task SaveTagsAsync()
    {
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(_tagMetadata.Values.ToList(), options);
            await File.WriteAllTextAsync(_tagsFilePath, json);
        }
        catch
        {
            // Ignore save errors
        }
    }

    public async Task<List<TagModel>> GetAllTagsAsync()
    {
        // 1. Get all tags from notes (source of truth for existence)
        var tagsFromNotes = await _dataService.GetDynamicTagsAsync();
        
        var result = new List<TagModel>();

        foreach (var tagNameOriginal in tagsFromNotes)
        {
            // Remove '#' prefix for metadata lookup
            var tagName = tagNameOriginal.TrimStart('#');
            
            if (_tagMetadata.TryGetValue(tagName, out var metadata))
            {
                result.Add(metadata);
            }
            else
            {
                // Create transient model for tags without metadata
                result.Add(new TagModel { Name = tagName });
            }
        }
        
        // Also include tags that have metadata but might not be in notes currently (optional, maybe distinct union?)
        // For now, let's stick to what's in notes + metadata overlay.
        
        return result.OrderByDescending(t => t.IsPinned).ThenBy(t => t.Name).ToList();
    }

    public TagModel GetTagMetadata(string tagName)
    {
        tagName = tagName.TrimStart('#');
        if (_tagMetadata.TryGetValue(tagName, out var tag))
        {
            return tag;
        }
        return new TagModel { Name = tagName };
    }

    public async Task UpdateTagMetadataAsync(TagModel tag)
    {
        _tagMetadata[tag.Name] = tag;
        await SaveTagsAsync();
    }

    public async Task RenameTagAsync(string oldName, string newName)
    {
        oldName = oldName.TrimStart('#');
        newName = newName.TrimStart('#');

        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)) return;

        // 1. Update Metadata
        if (_tagMetadata.TryRemove(oldName, out var metadata))
        {
            metadata.Name = newName;
            _tagMetadata[newName] = metadata;
            await SaveTagsAsync();
        }

        // 2. Batch Update Notes
        // logic to search all notes containing #oldName and replace with #newName
        var allNotes = await _dataService.SearchNotesAsync($"#{oldName}", "全部", null,  ViewModels.SortMode.CreatedDate); // Sort doesn't matter
        
        // Improved Regex for safe replacement (boundary check)
        var regex = new System.Text.RegularExpressions.Regex($@"(?<=^|\s)#{System.Text.RegularExpressions.Regex.Escape(oldName)}(?=$|\s)");

        foreach (var note in allNotes)
        {
            if (regex.IsMatch(note.Content))
            {
                note.Content = regex.Replace(note.Content, $"#{newName}");
                await _dataService.UpdateNoteAsync(note);
            }
        }
    }
}
