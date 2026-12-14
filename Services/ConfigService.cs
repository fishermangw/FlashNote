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
    private AppConfig _config;

    public ConfigService()
    {
        var appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FlashNote"
        );

        Directory.CreateDirectory(appDataPath);

        _configPath = Path.Combine(appDataPath, "config.json");
        _configBackupPath = _configPath + ".bak";

        _config = new AppConfig();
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

    public string DeviceId
    {
        get => string.IsNullOrWhiteSpace(_config.DeviceId) ? Environment.MachineName : _config.DeviceId;
        set => _config.DeviceId = string.IsNullOrWhiteSpace(value) ? Environment.MachineName : value.Trim();
    }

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
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                _config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                EnsureDefaults();
            }
            else
            {
                CreateDefaultConfig();
            }
        }
        catch (Exception ex)
        {
            if (TryRestoreFromBackup())
            {
                return;
            }

            Console.WriteLine($"Config load failed: {ex.Message}, create default config.");
            CreateDefaultConfig();
        }
    }

    public void SaveConfig()
    {
        try
        {
            EnsureDefaults();

            if (File.Exists(_configPath))
            {
                File.Copy(_configPath, _configBackupPath, overwrite: true);
            }

            var tempPath = _configPath + ".tmp";
            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(_config, options);
            File.WriteAllText(tempPath, json);

            File.Move(tempPath, _configPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Config save failed: {ex.Message}");
            throw;
        }
    }

    private bool TryRestoreFromBackup()
    {
        try
        {
            if (File.Exists(_configBackupPath))
            {
                var json = File.ReadAllText(_configBackupPath);
                _config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                EnsureDefaults();
                Console.WriteLine("Config restored from backup.");
                return true;
            }
        }
        catch
        {
            // ignored
        }

        return false;
    }

    private void CreateDefaultConfig()
    {
        var defaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "FlashNote"
        );

        var defaultLibrary = new LibraryInfo
        {
            Id = Guid.NewGuid().ToString(),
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
        Directory.CreateDirectory(Path.Combine(defaultPath, "images"));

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

        if (string.IsNullOrWhiteSpace(_config.DeviceId))
        {
            _config.DeviceId = Environment.MachineName;
        }

        if (string.IsNullOrWhiteSpace(_config.SyncRepositoryName))
        {
            _config.SyncRepositoryName = "flash-note";
        }
        else if (_config.SyncRepositoryName.Trim().Equals("flashnote-sync", StringComparison.OrdinalIgnoreCase))
        {
            _config.SyncRepositoryName = "flash-note";
        }

        if (string.IsNullOrWhiteSpace(_config.SyncBranch))
        {
            _config.SyncBranch = "master";
        }

        _config.Account ??= new AccountConfig();
    }
}
