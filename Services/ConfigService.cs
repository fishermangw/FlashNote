using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FlashNote.Models;

namespace FlashNote.Services;

public class ConfigService
{
    private const int CurrentConfigSchemaVersion = 2;
    private readonly string _configPath;
    private readonly string _configBackupPath;
    private readonly string _defaultLibraryPath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private AppConfig _config = new();
    private string? _lastSaved;

    public ConfigService() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlashNote"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FlashNote"))
    {
    }

    internal ConfigService(string configDirectory, string defaultLibraryPath)
    {
        Directory.CreateDirectory(configDirectory);
        _configPath = Path.Combine(configDirectory, "config.json");
        _configBackupPath = _configPath + ".bak";
        _defaultLibraryPath = defaultLibraryPath;
    }

    public string CurrentLibraryId
    {
        get => _config.CurrentLibraryId;
        set
        {
            _config.CurrentLibraryId = value;
            UpdateLastUsed(value);
        }
    }

    public List<LibraryInfo> Libraries => _config.Libraries;

    public double NoteFontSize
    {
        get => _config.NoteFontSize <= 0 ? 13.0 : _config.NoteFontSize;
        set => _config.NoteFontSize = value;
    }

    public string Language
    {
        get => string.IsNullOrWhiteSpace(_config.Language) ? "zh-CN" : _config.Language;
        set => _config.Language = string.IsNullOrWhiteSpace(value) ? "zh-CN" : value.Trim();
    }

    public string ThemeId
    {
        get => string.IsNullOrWhiteSpace(_config.ThemeId) ? "default" : _config.ThemeId;
        set => _config.ThemeId = string.IsNullOrWhiteSpace(value) ? "default" : value.Trim();
    }

    public string Hotkey
    {
        get => _config.Hotkey;
        set => _config.Hotkey = string.IsNullOrWhiteSpace(value) ? "Shift+Space" : value.Trim();
    }

    public bool AutoBackup
    {
        get => _config.AutoBackup;
        set => _config.AutoBackup = value;
    }

    public bool EnableReminders
    {
        get => _config.EnableReminders;
        set => _config.EnableReminders = value;
    }

    public bool InheritTag
    {
        get => _config.InheritTag;
        set => _config.InheritTag = value;
    }

    public bool SubmitOnDate
    {
        get => _config.SubmitOnDate;
        set => _config.SubmitOnDate = value;
    }

    public bool SyncEnabled
    {
        get => _config.SyncEnabled;
        set => _config.SyncEnabled = value;
    }

    public bool AutoSync
    {
        get => _config.AutoSync;
        set => _config.AutoSync = value;
    }

    public string SyncRepositoryUrl
    {
        get => _config.SyncRepositoryUrl?.Trim() ?? string.Empty;
        set => _config.SyncRepositoryUrl = value?.Trim() ?? string.Empty;
    }

    public string SyncRepositoryName
    {
        get => string.IsNullOrWhiteSpace(_config.SyncRepositoryName) ? "flash-note" : _config.SyncRepositoryName;
        set => _config.SyncRepositoryName = string.IsNullOrWhiteSpace(value) ? "flash-note" : value.Trim();
    }

    public string SyncBranch
    {
        get => string.IsNullOrWhiteSpace(_config.SyncBranch) ? "master" : _config.SyncBranch;
        set => _config.SyncBranch = string.IsNullOrWhiteSpace(value) ? "master" : value.Trim();
    }

    public string DeviceId => LibraryIO.DeviceId;

    public AccountConfig Account => _config.Account;

    public string ConfigDirectory => Path.GetDirectoryName(_configPath) ?? string.Empty;

    public LibraryInfo? GetCurrentLibrary()
    {
        return _config.Libraries.FirstOrDefault(l => l.Id == _config.CurrentLibraryId);
    }

    public LibraryInfo? GetLibrary(string libraryId)
    {
        return _config.Libraries.FirstOrDefault(l => l.Id == libraryId);
    }

    public void AddLibrary(LibraryInfo library)
    {
        _config.Libraries.Add(library);
    }

    public void RemoveLibrary(string libraryId)
    {
        _config.Libraries.RemoveAll(l => l.Id == libraryId);
    }

    private void UpdateLastUsed(string libraryId)
    {
        var library = GetLibrary(libraryId);
        if (library != null)
        {
            library.LastUsed = DateTime.Now;
        }
    }

    public void LoadConfig()
    {
        if (!File.Exists(_configPath) && !File.Exists(_configBackupPath))
        {
            CreateDefaultConfig();
            return;
        }

        var main = ReadConfig(_configPath, out var cleanMain);
        var backup = ReadConfig(_configBackupPath, out var cleanBackup);
        _config = main ?? backup ?? throw new InvalidDataException("配置和备份均无法读取，请检查配置文件。");
        EnsureDefaults();
        _lastSaved = JsonSerializer.Serialize(_config, JsonOptions);
        // 旧配置可能保存了令牌片段和计算机名，主文件及备份均仅保留受支持的字段。
        if (main == null || cleanMain)
            LibraryIO.AtomicWrite(_configPath, _lastSaved);
        if (cleanBackup)
            LibraryIO.AtomicWrite(_configBackupPath, backup == null ? _lastSaved : JsonSerializer.Serialize(backup, JsonOptions));
    }

    private static AppConfig? ReadConfig(string path, out bool clean)
    {
        clean = false;
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var config = root.Deserialize<AppConfig>();
            if (config?.Libraries == null || config.Libraries.Count == 0 ||
                config.Libraries.Any(l => l == null || string.IsNullOrWhiteSpace(l.Id) ||
                    string.IsNullOrWhiteSpace(l.Path) || !Path.IsPathFullyQualified(l.Path)))
                return null;

            clean = root.TryGetProperty("DeviceId", out _) ||
                (root.TryGetProperty("Account", out var account) && account.ValueKind == JsonValueKind.Object &&
                 account.TryGetProperty("TokenHint", out _));
            if (ScrubRepositoryUrl(config)) clean = true;
            if (clean)
            {
                config.SyncEnabled = false;
                config.AutoSync = false;
                foreach (var library in config.Libraries) library.SyncEnabled = false;
            }
            return config;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ScrubRepositoryUrl(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.SyncRepositoryUrl)) return false;
        if (Uri.TryCreate(config.SyncRepositoryUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.Host == "gitee.com")
        {
            if (uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0)
                return false;
            config.SyncRepositoryUrl = "https://gitee.com" + uri.AbsolutePath;
        }
        else
        {
            config.SyncRepositoryUrl = string.Empty;
        }

        config.SyncEnabled = false;
        config.AutoSync = false;
        return true;
    }

    public void SaveConfig() => SaveConfig(scrubBackup: false);

    public void SaveConfig(bool scrubBackup)
    {
        EnsureDefaults();
        var json = JsonSerializer.Serialize(_config, JsonOptions);
        if (scrubBackup || _lastSaved != null)
            LibraryIO.AtomicWrite(_configBackupPath, scrubBackup ? json : _lastSaved!);
        LibraryIO.AtomicWrite(_configPath, json);
        _lastSaved = json;
    }

    private void CreateDefaultConfig()
    {
        var defaultPath = _defaultLibraryPath;
        var defaultLibrary = new LibraryInfo
        {
            Id = LibraryManager.ReadLibraryId(defaultPath) ?? Guid.NewGuid().ToString(),
            Name = "我的笔记",
            Path = defaultPath,
            CreatedAt = DateTime.Now,
            LastUsed = DateTime.Now
        };

        _config = new AppConfig
        {
            CurrentLibraryId = defaultLibrary.Id,
            Libraries = new List<LibraryInfo> { defaultLibrary }
        };
        EnsureDefaults();

        Directory.CreateDirectory(defaultPath);

        SaveConfig();
    }

    private void EnsureDefaults()
    {
        if (_config.SchemaVersion <= 0 || _config.SchemaVersion < CurrentConfigSchemaVersion)
        {
            _config.SchemaVersion = CurrentConfigSchemaVersion;
        }

        if (string.IsNullOrWhiteSpace(_config.Language))
        {
            _config.Language = "zh-CN";
        }

        if (string.IsNullOrWhiteSpace(_config.ThemeId))
        {
            _config.ThemeId = "default";
        }

        if (string.IsNullOrWhiteSpace(_config.Hotkey))
            _config.Hotkey = "Shift+Space";

        if (_config.Libraries.Count > 0 && GetCurrentLibrary() == null)
            _config.CurrentLibraryId = _config.Libraries[0].Id;

        if (string.IsNullOrWhiteSpace(_config.SyncRepositoryName))
        {
            _config.SyncRepositoryName = "flash-note";
        }

        if (string.IsNullOrWhiteSpace(_config.SyncBranch))
        {
            _config.SyncBranch = "master";
        }

        ScrubRepositoryUrl(_config);
        _config.Account ??= new AccountConfig();
    }
}
