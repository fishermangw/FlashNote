using System;
using System.Collections.Generic;

namespace FlashNote.Models;

public class AppConfig
{
    public string Version { get; set; } = "1.0";
    public int SchemaVersion { get; set; } = 2;
    public string CurrentLibraryId { get; set; } = string.Empty;
    public List<LibraryInfo> Libraries { get; set; } = new();
    public double NoteFontSize { get; set; } = 13.0;

    public string Language { get; set; } = "zh-CN";
    public string ThemeId { get; set; } = "default";
    public bool SyncEnabled { get; set; }
    public bool AutoSync { get; set; }
    public string SyncRepositoryUrl { get; set; } = string.Empty;
    public string SyncRepositoryName { get; set; } = "flash-note";
    public string SyncBranch { get; set; } = "master";
    public string DeviceId { get; set; } = Environment.MachineName;

    public AccountConfig Account { get; set; } = new();
}

public class AccountConfig
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string TokenHint { get; set; } = string.Empty;
    public DateTime? LastLoginAt { get; set; }
}
