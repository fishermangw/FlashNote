using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using FlashNote.Services;

namespace FlashNote.Models;

public class NoteModel : INotifyPropertyChanged
{
    private string _content = string.Empty;
    private bool _isPinned;
    private string _imageName = string.Empty;
    private string _category = "全部"; 
    private bool _isDone;
    private DateTime? _targetDate; // 新增：目标日期

    public string Id { get; set; } = Guid.NewGuid().ToString();
    
    public string Content 
    { 
        get => _content;
        set { _content = value; OnPropertyChanged(); }
    }
    
    public string ImageName
    {
        get => _imageName;
        set { _imageName = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasImage)); OnPropertyChanged(nameof(FullPath)); }
    }

    public bool HasImage => !string.IsNullOrEmpty(ImageName);
    public string? FullPath => ImageService.GetFullPath(ImageName);

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    
    // 新增：目标/待办日期
    public DateTime? TargetDate
    {
        get => _targetDate;
        set { _targetDate = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsOverdue)); }
    }
    
    public bool IsPinned 
    { 
        get => _isPinned;
        set { _isPinned = value; OnPropertyChanged(); }
    }

    public string Category
    {
        get => _category;
        set { _category = value; OnPropertyChanged(); }
    }

    public bool IsDone
    {
        get => _isDone;
        set { _isDone = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsOverdue)); }
    }
    
    // 计算属性：是否逾期（有目标日期、未完成、且目标日期早于今天）
    public bool IsOverdue => TargetDate.HasValue && !IsDone && TargetDate.Value.Date < DateTime.Today;

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => 
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
