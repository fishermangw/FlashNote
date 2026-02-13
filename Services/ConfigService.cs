using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FlashNote.Models;

namespace FlashNote.Services;

/// <summary>
/// 配置服务 - 管理应用配置和笔记库列表
/// </summary>
public class ConfigService
{
    private readonly string _configPath;
    private readonly string _configBackupPath;
    private AppConfig _config;

    public ConfigService()
    {
        // 配置文件路径：%AppData%/FlashNote/config.json
        var appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FlashNote"
        );
        
        Directory.CreateDirectory(appDataPath);
        
        _configPath = Path.Combine(appDataPath, "config.json");
        _configBackupPath = _configPath + ".bak";
        
        _config = new AppConfig();
    }

    /// <summary>
    /// 当前激活的笔记库ID
    /// </summary>
    public string CurrentLibraryId
    {
        get => _config.CurrentLibraryId;
        set
        {
            _config.CurrentLibraryId = value;
            UpdateLastUsed(value);
        }
    }

    /// <summary>
    /// 所有笔记库列表
    /// </summary>
    public List<LibraryInfo> Libraries => _config.Libraries;

    /// <summary>
    /// 获取当前笔记库信息
    /// </summary>
    public LibraryInfo? GetCurrentLibrary()
    {
        return _config.Libraries.FirstOrDefault(l => l.Id == _config.CurrentLibraryId);
    }

    /// <summary>
    /// 根据ID获取笔记库信息
    /// </summary>
    public LibraryInfo? GetLibrary(string libraryId)
    {
        return _config.Libraries.FirstOrDefault(l => l.Id == libraryId);
    }

    /// <summary>
    /// 添加笔记库
    /// </summary>
    public void AddLibrary(LibraryInfo library)
    {
        _config.Libraries.Add(library);
    }

    /// <summary>
    /// 移除笔记库
    /// </summary>
    public void RemoveLibrary(string libraryId)
    {
        _config.Libraries.RemoveAll(l => l.Id == libraryId);
    }

    /// <summary>
    /// 更新笔记库的最后使用时间
    /// </summary>
    private void UpdateLastUsed(string libraryId)
    {
        var library = GetLibrary(libraryId);
        if (library != null)
        {
            library.LastUsed = DateTime.Now;
        }
    }

    /// <summary>
    /// 加载配置文件
    /// </summary>
    public void LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                _config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
            }
            else
            {
                // 首次启动，创建默认配置
                CreateDefaultConfig();
            }
        }
        catch (Exception ex)
        {
            // 尝试从备份恢复
            if (TryRestoreFromBackup())
            {
                return;
            }
            
            // 备份也失败，创建默认配置
            Console.WriteLine($"配置加载失败: {ex.Message}，创建默认配置");
            CreateDefaultConfig();
        }
    }

    /// <summary>
    /// 保存配置文件（原子写入）
    /// </summary>
    public void SaveConfig()
    {
        try
        {
            // 备份现有配置
            if (File.Exists(_configPath))
            {
                File.Copy(_configPath, _configBackupPath, overwrite: true);
            }

            // 原子写入：先写临时文件
            var tempPath = _configPath + ".tmp";
            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(_config, options);
            File.WriteAllText(tempPath, json);

            // 成功后重命名
            File.Move(tempPath, _configPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"配置保存失败: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// 尝试从备份恢复配置
    /// </summary>
    private bool TryRestoreFromBackup()
    {
        try
        {
            if (File.Exists(_configBackupPath))
            {
                var json = File.ReadAllText(_configBackupPath);
                _config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                Console.WriteLine("已从备份恢复配置");
                return true;
            }
        }
        catch
        {
            // 备份也损坏
        }
        return false;
    }

    /// <summary>
    /// 创建默认配置
    /// </summary>
    private void CreateDefaultConfig()
    {
        // 创建默认笔记库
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

        // 创建默认笔记库目录
        Directory.CreateDirectory(defaultPath);
        Directory.CreateDirectory(Path.Combine(defaultPath, "images"));

        // 保存配置
        SaveConfig();
    }
}
