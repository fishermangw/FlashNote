using System;
using System.IO;
using System.Linq;
using FlashNote.Models;

namespace FlashNote.Services;

/// <summary>
/// 笔记库管理器 - 负责笔记库的创建、切换、删除和验证
/// </summary>
public class LibraryManager
{
    private readonly ConfigService _configService;
    private readonly IDataService _dataService;
    private readonly ITagService _tagService;

    public LibraryManager(ConfigService configService, IDataService dataService, ITagService tagService)
    {
        _configService = configService;
        _dataService = dataService;
        _tagService = tagService;
    }

    /// <summary>
    /// 当前笔记库信息
    /// </summary>
    public LibraryInfo? CurrentLibrary => _configService.GetCurrentLibrary();

    /// <summary>
    /// 笔记库切换事件
    /// </summary>
    public event EventHandler? LibrarySwitched;

    /// <summary>
    /// 初始化当前笔记库
    /// </summary>
    public void Initialize()
    {
        var currentLibrary = CurrentLibrary;
        if (currentLibrary == null)
        {
            throw new InvalidOperationException("没有可用的笔记库");
        }

        // 确保笔记库目录存在
        EnsureLibraryDirectories(currentLibrary.Path);

        // 设置ImageService的images文件夹路径
        ImageService.SetImageFolder(currentLibrary.Path);

        // 初始化DataService (设置路径)
        _dataService.SetLibraryPath(currentLibrary.Path);
        
        // 初始化TagService
        _tagService.SetLibraryPath(currentLibrary.Path);
    }

    /// <summary>
    /// 创建新笔记库
    /// </summary>
    public LibraryInfo CreateLibrary(string name, string path)
    {
        // 验证路径
        if (!ValidateLibraryPath(path, out var errorMessage))
        {
            throw new ArgumentException(errorMessage);
        }

        // 检查是否已存在同名笔记库
        if (_configService.Libraries.Any(l => l.Name == name))
        {
            throw new ArgumentException($"笔记库\"{name}\"已存在");
        }

        // 创建笔记库信息
        var library = new LibraryInfo
        {
            Id = Guid.NewGuid().ToString(),
            Name = name,
            Path = path,
            CreatedAt = DateTime.Now,
            LastUsed = DateTime.Now
        };

        // 创建目录结构
        EnsureLibraryDirectories(path);

        // 初始化数据库
        var dbPath = GetDatabasePath(path);
        var tempDataService = new DataService(dbPath);
        // DataService的构造函数会自动初始化数据库

        // 添加到配置
        _configService.AddLibrary(library);
        _configService.SaveConfig();

        return library;
    }

    /// <summary>
    /// 切换笔记库
    /// </summary>
    public void SwitchLibrary(string libraryId)
    {
        var targetLibrary = _configService.GetLibrary(libraryId);
        if (targetLibrary == null)
        {
            throw new ArgumentException($"笔记库不存在: {libraryId}");
        }

        // 验证笔记库路径是否有效
        if (!Directory.Exists(targetLibrary.Path))
        {
            throw new InvalidOperationException($"笔记库路径不存在: {targetLibrary.Path}");
        }

        // 更新当前笔记库ID
        _configService.CurrentLibraryId = libraryId;
        _configService.SaveConfig();

        // 初始化新笔记库
        Initialize();

        // 触发切换事件
        LibrarySwitched?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 移除笔记库（仅从列表移除，不删除文件）
    /// </summary>
    public void RemoveLibrary(string libraryId)
    {
        // 不能移除当前正在使用的笔记库
        if (libraryId == _configService.CurrentLibraryId)
        {
            throw new InvalidOperationException("不能移除当前正在使用的笔记库");
        }

        // 至少保留一个笔记库
        if (_configService.Libraries.Count <= 1)
        {
            throw new InvalidOperationException("至少需要保留一个笔记库");
        }

        _configService.RemoveLibrary(libraryId);
        _configService.SaveConfig();
    }

    /// <summary>
    /// 验证笔记库路径有效性
    /// </summary>
    public bool ValidateLibraryPath(string path, out string errorMessage)
    {
        errorMessage = string.Empty;

        // 1. 路径格式有效
        if (string.IsNullOrWhiteSpace(path))
        {
            errorMessage = "路径不能为空";
            return false;
        }

        if (!Path.IsPathRooted(path))
        {
            errorMessage = "必须使用绝对路径";
            return false;
        }

        // 2. 不是系统关键目录
        var systemPaths = new[]
        {
            Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };

        if (systemPaths.Any(p => !string.IsNullOrEmpty(p) && path.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            errorMessage = "不能使用系统目录作为笔记库路径";
            return false;
        }

        // 3. 检查写入权限
        try
        {
            Directory.CreateDirectory(path);
            var testFile = Path.Combine(path, ".test");
            File.WriteAllText(testFile, "test");
            File.Delete(testFile);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            errorMessage = "没有权限访问此路径";
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = $"路径验证失败: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 确保笔记库目录结构存在
    /// </summary>
    private void EnsureLibraryDirectories(string libraryPath)
    {
        Directory.CreateDirectory(libraryPath);
        Directory.CreateDirectory(Path.Combine(libraryPath, "images"));
    }

    /// <summary>
    /// 获取数据库路径
    /// </summary>
    private string GetDatabasePath(string libraryPath)
    {
        return Path.Combine(libraryPath, "flashnote.db");
    }

    /// <summary>
    /// 获取当前DataService实例
    /// </summary>
    public IDataService GetDataService()
    {
        return _dataService;
    }
}
