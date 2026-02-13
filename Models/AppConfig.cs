using System;
using System.Collections.Generic;

namespace FlashNote.Models;

/// <summary>
/// 应用配置
/// </summary>
public class AppConfig
{
    /// <summary>
    /// 配置文件版本
    /// </summary>
    public string Version { get; set; } = "1.0";
    
    /// <summary>
    /// 当前激活的笔记库ID
    /// </summary>
    public string CurrentLibraryId { get; set; } = string.Empty;
    
    /// <summary>
    /// 所有笔记库列表
    /// </summary>
    public List<LibraryInfo> Libraries { get; set; } = new();
}
