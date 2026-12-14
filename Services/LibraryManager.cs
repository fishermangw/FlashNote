using System;
using System.IO;
using System.Linq;
using FlashNote.Models;

namespace FlashNote.Services;

public class LibraryManager
{
    private const string Marker = ".flashnote-id";
    private readonly ConfigService _configService;
    private readonly IDataService _dataService;
    private readonly ITagService _tagService;

    public LibraryManager(ConfigService configService, IDataService dataService, ITagService tagService)
    {
        _configService = configService;
        _dataService = dataService;
        _tagService = tagService;
    }

    public LibraryInfo? CurrentLibrary => _configService.GetCurrentLibrary();
    public event EventHandler? LibrarySwitched;
    public IDataService GetDataService() => _dataService;

    public void Initialize()
    {
        Enter();
        try
        {
            var current = CurrentLibrary ?? throw new InvalidOperationException("没有可用的笔记库");
            Prepare(current);
            Bind(current.Path);
        }
        finally { LibraryIO.Gate.Release(); }
    }

    public LibraryInfo CreateLibrary(string name, string path) =>
        Register(name, path, Guid.NewGuid().ToString());

    public LibraryInfo CreateLibrary(string name, string path, string id) =>
        Register(name, path, id, fromCloud: true);

    public LibraryInfo OpenLibrary(string name, string path) => Register(name, path, null);

    private LibraryInfo Register(string name, string path, string? newId, bool fromCloud = false)
    {
        Enter();
        try
        {
            name = name.Trim();
            if (name.Length == 0 || name.Any(char.IsControl))
                throw new ArgumentException("请输入有效的笔记库名称。");
            if (_configService.Libraries.Any(l => Same(l.Name, name)))
                throw new ArgumentException("该笔记库名称已存在。");

            path = Normalize(path);
            if (_configService.Libraries.Any(l => Same(Path.TrimEndingDirectorySeparator(Path.GetFullPath(l.Path)), path)))
                throw new ArgumentException("此路径已在笔记库列表中。");
            if (newId == null)
            {
                if (!Directory.Exists(Path.Combine(path, "Notes")))
                    throw new ArgumentException("请选择包含 Notes 文件夹的笔记库根目录。");
            }
            else if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            {
                throw new ArgumentException("新笔记库需要空目录。已有笔记库请使用“打开已有库”。");
            }

            var id = newId ?? ReadLibraryId(path) ?? Guid.NewGuid().ToString();
            if (!Guid.TryParseExact(id, "D", out var key) || key == Guid.Empty)
                throw new ArgumentException("无效的笔记库标识。");
            if (_configService.Libraries.Any(l => Guid.TryParse(l.Id, out var existing) && existing == key))
                throw new ArgumentException("此笔记库已注册，不能同时添加它的副本。");

            var library = new LibraryInfo { Id = id, Name = name, Path = path, SyncEnabled = fromCloud };
            Directory.CreateDirectory(path);
            Prepare(library);
            _configService.AddLibrary(library);
            try { _configService.SaveConfig(); }
            catch
            {
                _configService.Libraries.Remove(library);
                throw;
            }
            return library;
        }
        finally { LibraryIO.Gate.Release(); }
    }

    public void SwitchLibrary(string libraryId)
    {
        Enter();
        try
        {
            var previous = CurrentLibrary ?? throw new InvalidOperationException("没有可用的笔记库。");
            var target = _configService.GetLibrary(libraryId) ?? throw new ArgumentException("笔记库不存在。");
            if (target == previous) return;
            Prepare(target);
            var oldUsage = previous.LastUsed;
            var targetUsage = target.LastUsed;
            try
            {
                Bind(target.Path);
                _configService.CurrentLibraryId = target.Id;
                _configService.SaveConfig();
            }
            catch
            {
                _configService.CurrentLibraryId = previous.Id;
                previous.LastUsed = oldUsage;
                target.LastUsed = targetUsage;
                Bind(previous.Path);
                throw;
            }
        }
        finally { LibraryIO.Gate.Release(); }
        LibrarySwitched?.Invoke(this, EventArgs.Empty);
    }

    private void Bind(string path)
    {
        ImageService.SetImageFolder(path);
        _dataService.SetLibraryPath(path);
        _tagService.SetLibraryPath(path);
    }

    public void RemoveLibrary(string libraryId)
    {
        Enter();
        try
        {
            if (Same(_configService.CurrentLibraryId, libraryId) || _configService.Libraries.Count <= 1)
                throw new InvalidOperationException("不能移除当前正在使用的笔记库。");

            var list = _configService.Libraries;
            var index = list.FindIndex(l => l.Id == libraryId);
            if (index < 0) return;
            var library = list[index];
            list.RemoveAt(index);
            try { _configService.SaveConfig(scrubBackup: true); }
            catch
            {
                list.Insert(index, library);
                throw;
            }
        }
        finally { LibraryIO.Gate.Release(); }
    }

    private static void Enter()
    {
        if (!LibraryIO.Gate.Wait(0))
            throw new InvalidOperationException("笔记库正在读写，请稍后重试。");
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("必须使用绝对路径。");
        if (OperatingSystem.IsWindows() && (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable)))
            throw new ArgumentException("请选择本机磁盘或移动磁盘中的目录。");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetPathRoot(path) == path)
            throw new ArgumentException("请选择单独的笔记库目录。");
        var restricted = new[] {
            Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };
        if (restricted.Any(root => root.Length > 0 && (Same(root, path) ||
            path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("不能使用系统目录作为笔记库路径。");
        if (LibraryIO.IsLink(path))
            throw new IOException("笔记库路径中不能包含目录链接。");
        return path;
    }

    public bool ValidateLibraryPath(string path, out string errorMessage)
    {
        try
        {
            path = Normalize(path);
            Directory.CreateDirectory(path);
            Probe(path);
            errorMessage = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ExplainFailure(ex);
            return false;
        }
    }

    internal static string ExplainFailure(Exception error) => error switch
    {
        // Show only validation messages defined by this application. OS errors may contain user paths.
        ArgumentException or InvalidOperationException when error.TargetSite?.DeclaringType == typeof(LibraryManager)
            => error.Message,
        InvalidDataException => "笔记库标识无效或与配置不一致，请核对目录。",
        DirectoryNotFoundException => "请确认笔记库目录存在且磁盘已连接。",
        _ => "操作未完成，请检查目录、写入权限与磁盘空间。"
    };

    private static void Probe(string path)
    {
        using var probe = new FileStream(Path.Combine(path, Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    internal static string? ReadLibraryId(string path)
    {
        var marker = Path.Combine(path, Marker);
        if (LibraryIO.IsLink(marker) || Directory.Exists(marker))
            throw new InvalidDataException("笔记库标识文件无效。");
        if (!File.Exists(marker)) return null;
        if (new FileInfo(marker).Length > 100)
            throw new InvalidDataException("笔记库标识过长。");
        var id = File.ReadAllText(marker).Trim();
        if (!Guid.TryParseExact(id, "D", out var key) || key == Guid.Empty)
            throw new InvalidDataException("笔记库标识文件损坏。");
        return id;
    }

    private static void Prepare(LibraryInfo library)
    {
        var path = Normalize(library.Path);
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException("笔记库目录不可用，请检查磁盘或网络连接。");
        var id = ReadLibraryId(path);
        if (!Guid.TryParseExact(library.Id, "D", out var key) || key == Guid.Empty || (id != null && !Same(id, library.Id)))
            throw new InvalidDataException("目录中的库标识与配置不一致，请重新打开正确的笔记库。");
        foreach (var file in new[] { "Notes", "images", "tags.json" })
            if (LibraryIO.IsLink(Path.Combine(path, file)))
                throw new IOException("笔记库中不能包含文件或目录链接。");

        foreach (var dir in new[] { "Notes", "images" })
            Probe(Directory.CreateDirectory(Path.Combine(path, dir)).FullName);

        // 旧库首次打开时沿用配置中的 ID，移除后重开不会改变同步身份。
        if (id == null)
        {
            using var marker = new FileStream(Path.Combine(path, Marker), FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(marker);
            writer.Write(library.Id);
        }
    }
}
