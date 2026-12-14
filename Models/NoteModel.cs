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
    private string _linkedFolderPath = string.Empty;
    private string _category = "全部";
    private bool _isDone;
    private DateTime? _targetDate;
    private DateTime _updatedAt = DateTime.Now;
    private int _version = 1;
    private string _deviceId = LibraryIO.DeviceId;
    private bool _isDeleted;
    private int _schemaVersion = 2;

    public string Id { get; set; } = Guid.NewGuid().ToString();

    // 不从 Markdown 接受路径和摘要。保存时用磁盘原件校验，防止切库或并行编辑覆盖数据。
    public string LibraryPath { get; internal set; } = string.Empty;
    internal string DiskHash { get; set; } = string.Empty;
    internal string SourceId { get; set; } = string.Empty;
    internal string ExtraMetadata { get; set; } = string.Empty;

    public NoteModel Copy()
    {
        var copy = (NoteModel)MemberwiseClone();
        copy.PropertyChanged = null;
        return copy;
    }

    public string Content
    {
        get => _content;
        set { _content = value; OnPropertyChanged(); }
    }

    public string ImageName
    {
        get => _imageName;
        set
        {
            _imageName = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasImage));
            OnPropertyChanged(nameof(FullPath));
        }
    }

    public string LinkedFolderPath
    {
        get => _linkedFolderPath;
        set
        {
            _linkedFolderPath = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasLinkedFolder));
        }
    }

    public bool HasImage => !string.IsNullOrEmpty(ImageName);
    public bool HasLinkedFolder => !string.IsNullOrWhiteSpace(LinkedFolderPath);
    public string? FullPath => ImageService.GetFullPath(ImageName, LibraryPath);

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? TargetDate
    {
        get => _targetDate;
        set { _targetDate = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsOverdue)); }
    }

    public DateTime UpdatedAt
    {
        get => _updatedAt;
        set { _updatedAt = value; OnPropertyChanged(); }
    }

    public int Version
    {
        get => _version;
        set { _version = value; OnPropertyChanged(); }
    }

    public string DeviceId
    {
        get => _deviceId;
        set
        {
            _deviceId = string.IsNullOrWhiteSpace(value) ? LibraryIO.DeviceId : value;
            OnPropertyChanged();
        }
    }

    public bool IsDeleted
    {
        get => _isDeleted;
        set { _isDeleted = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsOverdue)); }
    }

    public int SchemaVersion
    {
        get => _schemaVersion;
        set { _schemaVersion = value <= 0 ? 1 : value; OnPropertyChanged(); }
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

    public bool IsOverdue => TargetDate.HasValue && !IsDone && !IsDeleted && TargetDate.Value.Date < DateTime.Today;

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
