using System;

namespace FlashNote.Models;

/// <summary>
/// 笔记库信息
/// </summary>
public class LibraryInfo
{
    /// <summary>
    /// 唯一标识符
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();
    
    /// <summary>
    /// 显示名称
    /// </summary>
    public string Name { get; set; } = string.Empty;
    
    /// <summary>
    /// 文件夹路径（绝对路径）
    /// </summary>
    public string Path { get; set; } = string.Empty;
    
    /// <summary>
    /// 仅当用户主动授权此库后才上传笔记。
    /// </summary>
    public bool SyncEnabled { get; set; }

    /// <summary>
    /// 创建时间
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    
    /// <summary>
    /// 最后使用时间
    /// </summary>
    public DateTime LastUsed { get; set; } = DateTime.Now;
}
