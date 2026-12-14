using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Threading;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using FlashNote.Models;
using FlashNote.Services;

namespace FlashNote.ViewModels;

public class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => 
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum SortMode
{
    PinnedFirst,  // 置顶优先（默认）
    TargetDate,   // 目标时间
    CreatedDate   // 创建时间
}

public class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    public RelayCommand(Action<object?> execute) => _execute = execute;
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => _execute(parameter);
}

public class MainViewModel : ViewModelBase
{
    private IDataService _dataService;
    private ITagService _tagService;
    private readonly ConfigService _configService;

    private string _inputText = "";
    private string _searchText = "";
    // private string _pendingImageName = ""; // Removed
    private string _currentCategory = "全部"; 

    private DateTime? _selectedDate; 
    private static string _lastUsedTag = ""; 
    private DateTime? _currentFilterDate = null;
    private NoteModel? _editingNote;
    private SortMode _sortMode = SortMode.PinnedFirst;
    
    // 防止重复提交标志
    private bool _isSubmitting = false;
    private int _notesLoadVersion = 0;

    public event Action? RequestClose;
    public event Action? QuickNoteSubmitted;

    public MainViewModel(IDataService dataService, ITagService tagService, ConfigService configService)
    {
        _dataService = dataService;
        _tagService = tagService;
        _configService = configService;
        Notes = new ObservableCollection<NoteModel>();
        RecentNotes = new ObservableCollection<NoteModel>(); 
        Categories = new ObservableCollection<string>();
        
        SubmitCommand = new RelayCommand(async _ => await SubmitAsync());
        DeleteCommand = new RelayCommand(async p => await DeleteAsync(p));
        CopyCommand = new RelayCommand(p => CopyAsync(p));
        TogglePinCommand = new RelayCommand(async p => await TogglePinAsync(p));
        StartEditCommand = new RelayCommand(p => StartEdit(p));
        SaveEditCommand = new RelayCommand(async _ => await SaveEditAsync());
        CancelEditCommand = new RelayCommand(_ => CancelEdit());
        // RemovePendingImageCommand = new RelayCommand(_ => RemovePendingImage());
        ChangeCategoryCommand = new RelayCommand(p => ChangeCategory(p as string));

        OpenStickyNoteCommand = new RelayCommand(p => OpenStickyNote(p));
        MarkAsDoneCommand = new RelayCommand(async p => await SetDoneStatusAsync(p, true)); 
        MarkAsUndoneCommand = new RelayCommand(async p => await SetDoneStatusAsync(p, false));
        FilterByDateCommand = new RelayCommand(p => FilterByDate(p as DateTime?));
        ChangeSortModeCommand = new RelayCommand(_ => ChangeSortMode());
        
        // 【优化】统一通过 Setter 触发逻辑
        SetTodayCommand = new RelayCommand(_ => SelectedDate = DateTime.Today);
        SetTomorrowCommand = new RelayCommand(_ => SelectedDate = DateTime.Today.AddDays(1));

        // Phase 1 Commands
        AddNewNoteCommand = new RelayCommand(async _ => await AddNewNoteAsync());
        IncreaseFontSizeCommand = new RelayCommand(_ => NoteFontSize = Math.Min(NoteFontSize + 2, 30));
        DecreaseFontSizeCommand = new RelayCommand(_ => NoteFontSize = Math.Max(NoteFontSize - 2, 10));
        AddFolderPathCommand = new RelayCommand(async p => await AddFolderPathAsync(p));
        OpenFolderPathCommand = new RelayCommand(p => OpenFolderPath(p));
        ClearFolderPathCommand = new RelayCommand(async p => await ClearFolderPathAsync(p));

        NoteFontSize = _configService.NoteFontSize;

        _ = RefreshDataAsync();
    }


    public ObservableCollection<NoteModel> Notes { get; }
    public ObservableCollection<NoteModel> RecentNotes { get; } 
    public ObservableCollection<string> Categories { get; }

    public string InputText
    {
        get => _inputText;
        set { _inputText = value; OnPropertyChanged(); }
    }

    public DateTime? SelectedDate
    {
        get => _selectedDate;
        set 
        { 
            if (_selectedDate != value)
            {
                _selectedDate = value; 
                OnPropertyChanged(); 
                OnPropertyChanged(nameof(SelectedDateText));
                
                // 【核心】只要选择了日期，且有内容，就尝试提交
                if (value.HasValue)
                {
                    _ = TrySubmit();
                }
            }
        }
    }

    // 尝试提交：只有当有内容时才提交
    private async Task TrySubmit()
    {
        if (!string.IsNullOrWhiteSpace(InputText))
        {
            await SubmitAsync();
        }
    }

    public string SelectedDateText => SelectedDate.HasValue ? SelectedDate.Value.ToString("MM-dd") : "日期";

    public string SearchText
    {
        get => _searchText;
        set 
        { 
            _searchText = value; 
            OnPropertyChanged();
            _ = LoadNotesAsync(value, CurrentCategory); 
        }
    }

    public string CurrentCategory
    {
        get => _currentCategory;
        set { _currentCategory = value; OnPropertyChanged(); }
    }



    public bool IsEditing => EditingNote != null;
    public NoteModel? EditingNote 
    { 
        get => _editingNote;
        set { _editingNote = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsEditing)); }
    }

    private string _editContentCopy = "";
    public string EditContentCopy
    {
        get => _editContentCopy;
        set { _editContentCopy = value; OnPropertyChanged(); }
    }

    public ICommand SubmitCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand TogglePinCommand { get; }
    public ICommand StartEditCommand { get; }
    public ICommand SaveEditCommand { get; }
    public ICommand CancelEditCommand { get; }
    // public ICommand RemovePendingImageCommand { get; }
    public ICommand ChangeCategoryCommand { get; }

    public ICommand OpenStickyNoteCommand { get; }
    public ICommand MarkAsDoneCommand { get; }
    public ICommand MarkAsUndoneCommand { get; }
    public ICommand SetTodayCommand { get; }
    public ICommand SetTomorrowCommand { get; }
    public ICommand FilterByDateCommand { get; }
    public ICommand ChangeSortModeCommand { get; }
    
    public SortMode CurrentSortMode
    {
        get => _sortMode;
        set { _sortMode = value; OnPropertyChanged(); OnPropertyChanged(nameof(SortModeText)); }
    }
    
    public string SortModeText => _sortMode switch
    {
        SortMode.PinnedFirst => "▲",
        SortMode.TargetDate => "◷",
        SortMode.CreatedDate => "◎",
        _ => "▲"
    };
    
    private void ChangeSortMode()
    {
        CurrentSortMode = _sortMode switch
        {
            SortMode.PinnedFirst => SortMode.TargetDate,
            SortMode.TargetDate => SortMode.CreatedDate,
            SortMode.CreatedDate => SortMode.PinnedFirst,
            _ => SortMode.PinnedFirst
        };
        _ = LoadNotesAsync(SearchText, CurrentCategory);
    } 

    private void FilterByDate(DateTime? date)
    {
        if (date == null) return;
        if (_currentFilterDate == date) _currentFilterDate = null; 
        else _currentFilterDate = date;
        OnPropertyChanged(nameof(CurrentFilterDate)); // Notify for binding
        _ = LoadNotesAsync(SearchText, CurrentCategory);
    }

    public DateTime? CurrentFilterDate => _currentFilterDate;

    // --- Phase 1: Optimization Features ---

    private double _noteFontSize = 13.0;
    public double NoteFontSize
    {
        get => _noteFontSize;
        set
        {
            _noteFontSize = value;
            OnPropertyChanged();
            _configService.NoteFontSize = value;
            _configService.SaveConfig();
        }
    }

    public ICommand AddNewNoteCommand { get; }
    public ICommand IncreaseFontSizeCommand { get; }
    public ICommand DecreaseFontSizeCommand { get; }
    public ICommand AddFolderPathCommand { get; }
    public ICommand OpenFolderPathCommand { get; }
    public ICommand ClearFolderPathCommand { get; }

    private async Task AddNewNoteAsync()
    {
        // 1. Create a new blank note
        var newNote = new NoteModel
        {
            Content = "",
            CreatedAt = DateTime.Now,
            Category = "全部"
        };

        // 2. Save it
        await _dataService.AddNoteAsync(newNote);

        // 3. Refresh list
        await RefreshDataAsync();

        // 4. Find the note (it should be the first one since we just added it and default sort is usually by date or pin)
        // Note: RefreshDataAsync might reorder things. Let's find it by ID if possible, but ID is generated by DB.
        // For simplicity, we can assume it's in the list.
        // Actually, let's just use the object we created if we don't need the ID immediately, 
        // but for opening a StickyNote, we might need a persisted ID if we update it.
        // The DataService.AddNoteAsync (SQLite) usually updates the ID of the object.
        
        // 5. Open it in StickyNoteWindow
        OpenStickyNote(newNote, true); // Open in Edit Mode
    }

    private async Task AddFolderPathAsync(object? parameter)
    {
        if (parameter is not NoteModel note) return;

        using var dialog = new FolderBrowserDialog
        {
            Description = "选择要关联的文件夹",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = string.IsNullOrWhiteSpace(note.LinkedFolderPath) ? string.Empty : note.LinkedFolderPath
        };

        if (dialog.ShowDialog() == DialogResult.OK)
        {
            note.LinkedFolderPath = dialog.SelectedPath;
            await _dataService.UpdateNoteAsync(note);
            await LoadNotesAsync(SearchText, CurrentCategory);
        }
    }

    private void OpenFolderPath(object? parameter)
    {
        if (parameter is not NoteModel note || string.IsNullOrWhiteSpace(note.LinkedFolderPath)) return;
        if (!System.IO.Directory.Exists(note.LinkedFolderPath)) return;

        Process.Start(new ProcessStartInfo
        {
            FileName = note.LinkedFolderPath,
            UseShellExecute = true
        });
    }

    private async Task ClearFolderPathAsync(object? parameter)
    {
        if (parameter is not NoteModel note || string.IsNullOrWhiteSpace(note.LinkedFolderPath)) return;
        note.LinkedFolderPath = string.Empty;
        await _dataService.UpdateNoteAsync(note);
        await LoadNotesAsync(SearchText, CurrentCategory);
    }

    public void OpenStickyNote(object? parameter, bool startEditing = false)
    {
        if (parameter is NoteModel note)
        {
            var mousePos = System.Windows.Forms.Cursor.Position;
            var sticky = new StickyNoteWindow(note, _dataService, async () =>
            {
                await LoadNotesAsync();
            });
            sticky.Left = mousePos.X - 110;
            sticky.Top = mousePos.Y - 20;
            if (startEditing) 
            {
                sticky.IsEditing = true;
            }
            sticky.Show();
        }
    }

    // 多图片支持改动：移除 PendingImageName 和 HandlePaste
    // 图片现在直接作为 Markdown 链接插入到 InputText 中

    private async Task RefreshDataAsync()

    {
        await LoadNotesAsync(SearchText, CurrentCategory);
        await RefreshCategoriesAsync();
        await RefreshRecentNotesAsync(); 
    }

    private async Task RefreshRecentNotesAsync()
    {
        var todayPending = await _dataService.GetTodayPendingNotesAsync(5);
        RecentNotes.Clear();
        foreach(var note in todayPending) RecentNotes.Add(note);
    }

    public void UpdateDataService(IDataService newDataService)
    {
        _dataService = newDataService;
        _ = RefreshDataAsync();
    }

    public async Task ReloadForLibrarySwitchAsync()
    {
        _currentFilterDate = null;
        OnPropertyChanged(nameof(CurrentFilterDate));
        CurrentCategory = "全部";
        SearchText = string.Empty;
        await RefreshDataAsync();
    }


    public async Task RefreshAfterQuickEditAsync(bool fromQuickCreate)
    {
        if (fromQuickCreate)
        {
            if (_currentFilterDate.HasValue)
            {
                _currentFilterDate = null;
                OnPropertyChanged(nameof(CurrentFilterDate));
            }

            if (!string.IsNullOrEmpty(_searchText))
            {
                _searchText = string.Empty;
                OnPropertyChanged(nameof(SearchText));
            }

            if (CurrentCategory != "全部")
            {
                CurrentCategory = "全部";
            }
        }

        await RefreshDataAsync();
    }

    public async Task LoadNotesAsync(string keyword = "", string category = "全部")

    {
        var requestVersion = Interlocked.Increment(ref _notesLoadVersion);
        var notes = await _dataService.SearchNotesAsync(keyword, category, _currentFilterDate, CurrentSortMode);
        if (requestVersion != Volatile.Read(ref _notesLoadVersion))
        {
            return;
        }

        Notes.Clear();
        foreach (var note in notes)
        {
            Notes.Add(note);
        }

        // Some UI templates/virtualization paths can miss rapid Clear/Add sequences.
        // Raising Notes property changed provides a conservative refresh signal.
        OnPropertyChanged(nameof(Notes));
    }

    private async Task RefreshCategoriesAsync()
    {
        var fullTags = await _dataService.GetDynamicTagsAsync();
        var currentSelection = CurrentCategory;
        var shortTags = new HashSet<string>();
        foreach (var tag in fullTags)
        {
            if (tag.Length > 1) shortTags.Add(tag.Substring(1, 1));
        }

        Categories.Clear();
        Categories.Add("全部"); 
        foreach (var charTag in shortTags) Categories.Add(charTag);
        Categories.Add("归档");

        if (Categories.Contains(currentSelection))
            CurrentCategory = currentSelection;
        else
            CurrentCategory = "全部";
    }

    private void ChangeCategory(string? category)
    {
        if (string.IsNullOrEmpty(category)) return;
        CurrentCategory = category;
        _ = LoadNotesAsync(SearchText, CurrentCategory);
    }

    // 【核心修复】防抖动提交
    private async Task SubmitAsync()
    {
        if (_isSubmitting) return; // 防止重复点击
        if (string.IsNullOrWhiteSpace(InputText)) 
        {
            RequestClose?.Invoke();
            return;
        }

        _isSubmitting = true;
        try
        {
            string finalContent = InputText;
            var tagRegex = new Regex(@"#[^\s]+");
            var match = tagRegex.Match(finalContent);

            if (match.Success) _lastUsedTag = match.Value;
            else if (!string.IsNullOrEmpty(_lastUsedTag)) finalContent = $"{_lastUsedTag} {finalContent}";

            string coverImage = string.Empty;
            var imgMatch = Regex.Match(finalContent, @"!\[.*?\]\((.*?)\)");
            if (imgMatch.Success)
            {
                coverImage = imgMatch.Groups[1].Value;
            }

            var newNote = new NoteModel
            {
                Content = finalContent,
                ImageName = coverImage,
                CreatedAt = DateTime.Now,
                TargetDate = SelectedDate,
                Category = "全部"
            };

            await _dataService.AddNoteAsync(newNote);
            await RefreshAfterQuickEditAsync(fromQuickCreate: true);
            QuickNoteSubmitted?.Invoke();

            InputText = "";
            SelectedDate = null;
            RequestClose?.Invoke();
        }
        finally
        {
            _isSubmitting = false;
        }
    }

    private async Task DeleteAsync(object? parameter)
    {
        if (parameter is NoteModel note)
        {
            await _dataService.DeleteNoteAsync(note.Id);
            Notes.Remove(note);
            await RefreshCategoriesAsync();
            await RefreshRecentNotesAsync();
        }
    }

    private async Task SetDoneStatusAsync(object? parameter, bool isDone)
    {
        if (parameter is NoteModel note)
        {
            if (note.IsDone == isDone) return;
            note.IsDone = isDone;
            await _dataService.UpdateNoteAsync(note);
            await LoadNotesAsync(SearchText, CurrentCategory);
            await RefreshRecentNotesAsync();
        }
    }

    private void CopyAsync(object? parameter)
    {
        if (parameter is NoteModel note) System.Windows.Clipboard.SetText(note.Content);
    }

    private async Task TogglePinAsync(object? parameter)
    {
        if (parameter is NoteModel note)
        {
            note.IsPinned = !note.IsPinned;
            await _dataService.UpdateNoteAsync(note);
            await LoadNotesAsync(SearchText, CurrentCategory);
        }
    }

    private void StartEdit(object? parameter)
    {
        if (parameter is NoteModel note)
        {
            EditingNote = note;
            EditContentCopy = note.Content;
        }
    }

    private async Task SaveEditAsync()
    {
        if (EditingNote != null)
        {
            EditingNote.Content = EditContentCopy;
            await _dataService.UpdateNoteAsync(EditingNote);
            EditingNote = null; 
            await RefreshCategoriesAsync();
            await RefreshRecentNotesAsync();
        }
    }

    private void CancelEdit()
    {
        EditingNote = null;
    }

    // Old OpenStickyNote removed, using the one defined above.
}
