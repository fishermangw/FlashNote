using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FlashNote.Models;
using FlashNote.ViewModels;


namespace FlashNote.Services;

public class DataService : IDataService
{
    private string _notesFolder;
    private const int CurrentNoteSchemaVersion = 2;
    private readonly string _deviceId = Environment.MachineName;

    public event Action? NotesChanged;

    // 默认构造函数（用于DI）
    public DataService()
    {
        // 初始为空或默认路径，等待 SetLibraryPath 调用
        _notesFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlashNote", "Notes");
        if (!Directory.Exists(_notesFolder)) Directory.CreateDirectory(_notesFolder);
    }

    // 兼容旧代码的构造函数
    public DataService(string libraryPath)
    {
        SetLibraryPath(libraryPath);
    }

    // 内存缓存/索引 (key: id)
    private System.Collections.Concurrent.ConcurrentDictionary<string, NoteModel> _noteCache = new();
    private bool _isCacheInitialized = false;
    private readonly System.Threading.SemaphoreSlim _cacheLock = new(1, 1);

    public void SetLibraryPath(string libraryPath)
    {
        _notesFolder = Path.Combine(libraryPath, "Notes");
        if (!Directory.Exists(_notesFolder)) Directory.CreateDirectory(_notesFolder);
        
        // 切换库时清空缓存
        _noteCache.Clear();
        _isCacheInitialized = false;
    }

    /// <summary>
    /// 获取所有笔记（优先从缓存读取）
    /// </summary>
    private async Task<List<NoteModel>> LoadAllNotesAsync()
    {
        if (_isCacheInitialized)
        {
            return _noteCache.Values.ToList();
        }

        await _cacheLock.WaitAsync();
        try
        {
            if (!_isCacheInitialized)
            {
                await InitializeCacheLockedAsync();
            }
            return _noteCache.Values.ToList();
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    private async Task InitializeCacheLockedAsync()
    {
        if (_isCacheInitialized) return;

        if (!Directory.Exists(_notesFolder))
        {
            _noteCache.Clear();
            _isCacheInitialized = true;
            return;
        }

        var files = Directory.GetFiles(_notesFolder, "*.md");
        var tasks = files.Select(async file =>
        {
            try { return await ParseNoteFileAsync(file); }
            catch { return null; }
        });

        var results = await Task.WhenAll(tasks);

        _noteCache.Clear();
        foreach (var note in results)
        {
            if (note != null)
            {
                NormalizeNoteMetadata(note, incrementVersion: false);
                _noteCache[note.Id] = note;
            }
        }

        _isCacheInitialized = true;
    }

    /// <summary>
    /// 添加新笔记
    /// </summary>
    public async Task AddNoteAsync(NoteModel note)
    {
        var changed = false;
        await _cacheLock.WaitAsync();
        try
        {
            if (!_isCacheInitialized)
            {
                await InitializeCacheLockedAsync();
            }

            if (string.IsNullOrWhiteSpace(note.Id))
            {
                note.Id = Guid.NewGuid().ToString();
            }

            NormalizeNoteMetadata(note, incrementVersion: false);
            note.IsDeleted = false;
            _noteCache[note.Id] = note;
            await SaveNoteToFileAsync(note);
            changed = true;
        }
        finally
        {
            _cacheLock.Release();
        }

        if (changed)
        {
            RaiseNotesChanged();
        }
    }

    /// <summary>
    /// 删除笔记
    /// </summary>
    public async Task DeleteNoteAsync(string id)
    {
        var changed = false;
        await _cacheLock.WaitAsync();
        try
        {
            if (!_isCacheInitialized)
            {
                await InitializeCacheLockedAsync();
            }

            var existing = _noteCache.TryGetValue(id, out var cached) ? cached : null;
            var tombstone = existing ?? new NoteModel { Id = id, CreatedAt = DateTime.Now };
            tombstone.IsDeleted = true;
            tombstone.IsDone = true;
            NormalizeNoteMetadata(tombstone, incrementVersion: true);
            _noteCache[id] = tombstone;
            await SaveNoteToFileAsync(tombstone);
            changed = true;
        }
        finally
        {
            _cacheLock.Release();
        }

        if (changed)
        {
            RaiseNotesChanged();
        }
    }

    /// <summary>
    /// 更新笔记
    /// </summary>
    public async Task UpdateNoteAsync(NoteModel note)
    {
        var changed = false;
        await _cacheLock.WaitAsync();
        try
        {
            if (!_isCacheInitialized)
            {
                await InitializeCacheLockedAsync();
            }

            NormalizeNoteMetadata(note, incrementVersion: true);
            _noteCache[note.Id] = note;
            await SaveNoteToFileAsync(note);
            changed = true;
        }
        finally
        {
            _cacheLock.Release();
        }

        if (changed)
        {
            RaiseNotesChanged();
        }
    }

    /// <summary>
    /// 搜索/查询笔记
    /// </summary>
    /// <summary>
    /// 搜索/查询笔记
    /// </summary>
    public async Task<List<NoteModel>> SearchNotesAsync(string keyword, string category, DateTime? filterDate, SortMode sortMode)
    {
        var allNotes = await LoadAllNotesAsync();

        IEnumerable<NoteModel> query = allNotes.Where(n => !n.IsDeleted);

        if (category == "归档")
        {
            query = query.Where(n => n.IsDone);
        }
        else
        {
            query = query.Where(n => !n.IsDone);

            // 2. 分类/标签过滤
            if (category != "全部")
            {
                if (category.StartsWith("#"))
                {
                    // 标签过滤：内容中包含 #Tag
                    query = query.Where(n => n.Content.Contains(category, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    // 分类过滤（其实也是一种标签，当前实现复用了标签逻辑）
                    query = query.Where(n => n.Content.Contains($"#{category}", StringComparison.OrdinalIgnoreCase));
                }
            }
        }

        // 3. 日期过滤
        if (filterDate.HasValue)
        {
            var dateStr = filterDate.Value.ToString("yyyy-MM-dd");
            query = query.Where(n => n.TargetDate.HasValue && n.TargetDate.Value.ToString("yyyy-MM-dd") == dateStr);
        }

        // 4. 关键词搜索
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(n => 
                n.Content.Contains(keyword, StringComparison.OrdinalIgnoreCase) || 
                (!string.IsNullOrEmpty(n.ImageName) && n.ImageName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            );
        }

        // 5. 排序逻辑
        query = sortMode switch
        {
            SortMode.PinnedFirst => query
                .OrderByDescending(n => n.IsPinned)
                .ThenBy(n => n.TargetDate.HasValue ? 0 : 1) // 有目标日期的排前面
                .ThenBy(n => n.TargetDate)
                .ThenByDescending(n => n.CreatedAt),
            
            SortMode.TargetDate => query
                .OrderBy(n => n.TargetDate.HasValue ? 0 : 1)
                .ThenBy(n => n.TargetDate)
                .ThenByDescending(n => n.IsPinned)
                .ThenByDescending(n => n.CreatedAt),
            
            SortMode.CreatedDate => query
                .OrderByDescending(n => n.CreatedAt),
            
            _ => query // 默认
                .OrderByDescending(n => n.IsPinned)
                .ThenByDescending(n => n.CreatedAt)
        };

        return query.Take(200).ToList();
    }

    /// <summary>
    /// 获取今日待办且未完成的笔记
    /// </summary>
    /// <summary>
    /// 获取今日待办且未完成的笔记
    /// </summary>
    public async Task<List<NoteModel>> GetTodayPendingNotesAsync(int limit)
    {
        var allNotes = await LoadAllNotesAsync();
        return allNotes
            .Where(n => !n.IsDeleted && !n.IsDone && n.TargetDate.HasValue && n.TargetDate.Value.Date == DateTime.Today)
            .OrderByDescending(n => n.IsPinned)
            .ThenByDescending(n => n.CreatedAt)
            .Take(limit)
            .ToList();
    }

    /// <summary>
    /// 获取所有动态标签（从内容解析 #tag）
    /// </summary>
    public async Task<List<string>> GetDynamicTagsAsync()
    {
        var allNotes = await LoadAllNotesAsync();
        var tags = new HashSet<string>();
        // 简单匹配以#开头，直到空白字符
        var regex = new System.Text.RegularExpressions.Regex(@"#[^\s]+");

        foreach (var note in allNotes)
        {
            if (note.IsDeleted) continue;
            if (!string.IsNullOrEmpty(note.Content))
            {
                foreach (System.Text.RegularExpressions.Match match in regex.Matches(note.Content))
                {
                    tags.Add(match.Value);
                }
            }
        }
        
        return tags.OrderBy(t => t).ToList();
    }

    // --- 内部辅助方法 ---




    private async Task<NoteModel?> ParseNoteFileAsync(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        
        var lines = await File.ReadAllLinesAsync(filePath);
        if (lines.Length == 0) return null;

        // 简单的 Front Matter 解析
        // 格式：
        // ---
        // key: value
        // ---
        // content...

        if (lines[0].Trim() != "---") return null; // 必须以 --- 开头

        var note = new NoteModel();
        // 尝试从文件名获取ID（如果文件名为 GUID.md）
        note.Id = Path.GetFileNameWithoutExtension(filePath);

        int contentStartLine = 0;
        bool foundEnd = false;

        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line == "---")
            {
                contentStartLine = i + 1;
                foundEnd = true;
                break;
            }

            var parts = line.Split(new[] { ':' }, 2);
            if (parts.Length == 2)
            {
                var key = parts[0].Trim().ToLower();
                var value = parts[1].Trim();

                switch (key)
                {
                    case "id": note.Id = value; break;
                    case "created": 
                        if (DateTime.TryParse(value, out var dt)) note.CreatedAt = dt; 
                        break;
                    case "updated":
                        if (DateTime.TryParse(value, out var udt)) note.UpdatedAt = udt;
                        break;
                    case "version":
                        if (int.TryParse(value, out var version)) note.Version = version;
                        break;
                    case "device":
                        note.DeviceId = value;
                        break;
                    case "deleted":
                        if (bool.TryParse(value, out var deleted)) note.IsDeleted = deleted;
                        break;
                    case "schema":
                        if (int.TryParse(value, out var schema)) note.SchemaVersion = schema;
                        break;
                    case "pinned": 
                        if (bool.TryParse(value, out var p)) note.IsPinned = p; 
                        break;
                    case "done": 
                        if (bool.TryParse(value, out var d)) note.IsDone = d; 
                        break;
                    case "image": note.ImageName = value; break;
                    case "folder": note.LinkedFolderPath = value; break;
                    case "category": note.Category = value; break;
                    case "target": 
                        if (DateTime.TryParse(value, out var td)) note.TargetDate = td; 
                        break;
                }
            }
        }

        if (foundEnd && contentStartLine < lines.Length)
        {
            // 只跳过写入时添加的分隔空行，保留正文中的空行和 Markdown 行尾空格。
            if (lines[contentStartLine].Length == 0) contentStartLine++;
            note.Content = string.Join(Environment.NewLine, lines, contentStartLine, lines.Length - contentStartLine);
        }
        else
        {
            // 如果没有正确结束，或只有头信息
            note.Content = string.Empty;
        }

        return note;
    }

    private async Task SaveNoteToFileAsync(NoteModel note)
    {
        NormalizeNoteMetadata(note, incrementVersion: false);

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"id: {note.Id}");
        sb.AppendLine($"created: {note.CreatedAt:o}"); // ISO 8601
        sb.AppendLine($"updated: {note.UpdatedAt:o}");
        sb.AppendLine($"version: {note.Version}");
        sb.AppendLine($"device: {note.DeviceId}");
        sb.AppendLine($"schema: {note.SchemaVersion}");
        sb.AppendLine($"deleted: {note.IsDeleted.ToString().ToLower()}");
        sb.AppendLine($"pinned: {note.IsPinned.ToString().ToLower()}");
        sb.AppendLine($"done: {note.IsDone.ToString().ToLower()}");
        if (!string.IsNullOrEmpty(note.ImageName)) sb.AppendLine($"image: {note.ImageName}");
        if (!string.IsNullOrWhiteSpace(note.LinkedFolderPath)) sb.AppendLine($"folder: {note.LinkedFolderPath}");
        if (!string.IsNullOrEmpty(note.Category)) sb.AppendLine($"category: {note.Category}");
        if (note.TargetDate.HasValue) sb.AppendLine($"target: {note.TargetDate.Value:o}");
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine(note.Content);

        var filePath = Path.Combine(_notesFolder, $"{note.Id}.md");
        await File.WriteAllTextAsync(filePath, sb.ToString());
    }

    private void NormalizeNoteMetadata(NoteModel note, bool incrementVersion)
    {
        if (note.CreatedAt == default)
        {
            note.CreatedAt = DateTime.Now;
        }

        if (note.UpdatedAt == default)
        {
            note.UpdatedAt = note.CreatedAt;
        }

        if (note.Version <= 0)
        {
            note.Version = 1;
        }

        if (string.IsNullOrWhiteSpace(note.DeviceId))
        {
            note.DeviceId = _deviceId;
        }

        if (note.SchemaVersion <= 0 || note.SchemaVersion < CurrentNoteSchemaVersion)
        {
            note.SchemaVersion = CurrentNoteSchemaVersion;
        }

        if (incrementVersion)
        {
            note.Version += 1;
            note.UpdatedAt = DateTime.Now;
            note.DeviceId = _deviceId;
        }
    }

    private void RaiseNotesChanged()
    {
        try
        {
            NotesChanged?.Invoke();
        }
        catch
        {
            // Never interrupt note persistence when a subscriber fails.
        }
    }
}
