using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FlashNote.Models;
using FlashNote.Services;
using Forms = System.Windows.Forms;

namespace FlashNote.ViewModels;

public enum SortMode { PinnedFirst, TargetDate, CreatedDate }

public sealed class RelayCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly IDataService _data;
    private readonly ConfigService _config;
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private string _libraryId = "";
    private string _inputText = "", _searchText = "", _lastTag = "";
    private DateTime? _selectedDate, _reminder;
    private int _refreshVersion;
    private bool _draftDirty;
    private string? _deletedId;
    private string _status = "";
    private string _category = "全部";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? key = null) => PropertyChanged?.Invoke(this, new(key));

    public event Action? RequestClose;
    public bool IsSubmitting { get; private set; }
    public IReadOnlyList<NoteModel> Notes { get; private set; } = [];
    public IReadOnlyList<NoteModel> RecentNotes { get; private set; } = [];
    public IReadOnlyList<string> Categories { get; private set; } = [];
    public string CurrentCategory { get => _category; private set { _category = value; Changed(); } }
    public DateTime? CurrentFilterDate { get; private set; }
    public SortMode CurrentSortMode { get; private set; }
    public string SortModeText => CurrentSortMode switch { SortMode.TargetDate => "◷", SortMode.CreatedDate => "◎", _ => "▲" };
    public double NoteFontSize => _config.NoteFontSize;
    public bool CanUndo => _deletedId != null;
    public string Status { get => _status; set { _status = value; Changed(); } }
    public string InputText
    {
        get => _inputText;
        set { if (_inputText == value) return; _inputText = value ?? ""; Changed(); DraftChanged(); }
    }
    public DateTime? SelectedDate
    {
        get => _selectedDate;
        set
        {
            if (_selectedDate == value) return;
            _selectedDate = value;
            Changed();
            Changed(nameof(SelectedDateText));
            DraftChanged();
            if (value.HasValue && _config.SubmitOnDate && !string.IsNullOrWhiteSpace(InputText))
                SubmitCommand.Execute(null);
        }
    }
    public string SelectedDateText => SelectedDate?.ToString("MM-dd") ?? "日期";
    public string ReminderPreview => _reminder.HasValue ? $"提醒 · {_reminder:MM-dd HH:mm}" : "";
    public string SearchText
    {
        get => _searchText;
        set { if (_searchText == value) return; _searchText = value ?? ""; Changed(); _ = RefreshAsync(true); }
    }

    public ICommand SubmitCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand HistoryCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand TogglePinCommand { get; }
    public ICommand MarkAsDoneCommand { get; }
    public ICommand MarkAsUndoneCommand { get; }
    public ICommand SetTodayCommand { get; }
    public ICommand SetTomorrowCommand { get; }
    public ICommand ChangeCategoryCommand { get; }
    public ICommand ChangeSortModeCommand { get; }
    public ICommand FilterByDateCommand { get; }
    public ICommand IncreaseFontSizeCommand { get; }
    public ICommand DecreaseFontSizeCommand { get; }
    public ICommand AddFolderPathCommand { get; }
    public ICommand OpenFolderPathCommand { get; }
    public ICommand ClearFolderPathCommand { get; }
    public ICommand SnoozeCommand { get; }

    public MainViewModel(IDataService dataService, ConfigService configService)
    {
        _data = dataService;
        _config = configService;
        _draftTimer.Tick += (_, _) => FlushDraft();
        LoadDraft();
        SubmitCommand = Command(_ => SubmitAsync());
        DeleteCommand = Command(async n =>
        {
            if (n is not { IsDeleted: false }) return;
            await _data.DeleteNoteAsync(n.Id);
            if (!Current(n)) return;
            SetUndo(n.Id);
            Status = "已移到回收站，可撤销";
            await RefreshAsync();
        });
        RestoreCommand = Command(n => RestoreAsync(n?.Id));
        UndoCommand = Command(_ => RestoreAsync(_deletedId));
        HistoryCommand = Command(HistoryAsync);
        CopyCommand = Command(n => { if (n != null) Clipboard.SetText(n.Content); return Task.CompletedTask; });
        TogglePinCommand = Edit(n => n.IsPinned = !n.IsPinned);
        MarkAsDoneCommand = Edit(n => n.IsDone = true);
        MarkAsUndoneCommand = Edit(n => n.IsDone = false);
        var snooze = Edit(n => { n.TargetDate = DateTime.Now.AddMinutes(10); n.IsDone = false; });
        SnoozeCommand = new RelayCommand(p =>
        {
            if (!_config.EnableReminders) { Status = "请先在常规设置中启用提醒，原日期已保留。"; return; }
            snooze.Execute(p);
        });
        SetTodayCommand = new RelayCommand(_ => SelectedDate = DateTime.Today);
        SetTomorrowCommand = new RelayCommand(_ => SelectedDate = DateTime.Today.AddDays(1));
        ChangeCategoryCommand = new RelayCommand(p => { if (p is string category) SelectCategory(category); });
        ChangeSortModeCommand = new RelayCommand(_ =>
        {
            CurrentSortMode = (SortMode)(((int)CurrentSortMode + 1) % 3);
            Changed(nameof(SortModeText));
            _ = RefreshAsync();
        });
        FilterByDateCommand = new RelayCommand(p =>
        {
            if (p is not DateTime day) return;
            CurrentFilterDate = CurrentFilterDate == day.Date ? null : day.Date;
            Changed(nameof(CurrentFilterDate));
            _ = RefreshAsync();
        });
        IncreaseFontSizeCommand = Command(_ => ResizeText(2));
        DecreaseFontSizeCommand = Command(_ => ResizeText(-2));
        AddFolderPathCommand = Command(async n =>
        {
            if (n is not { IsDeleted: false }) return;
            using var dialog = new Forms.FolderBrowserDialog { Description = "选择仅在本机使用的文件夹" };
            if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
            if (!IsLocal(dialog.SelectedPath)) throw new IOException();
            var edited = n.Copy();
            edited.LinkedFolderPath = dialog.SelectedPath;
            await _data.UpdateNoteAsync(edited);
            await RefreshAsync();
        });
        ClearFolderPathCommand = Edit(n => n.LinkedFolderPath = "");
        OpenFolderPathCommand = Command(n =>
        {
            if (n == null || !IsLocal(n.LinkedFolderPath)) throw new IOException();
            Process.Start(new ProcessStartInfo { FileName = Path.GetFullPath(n.LinkedFolderPath), UseShellExecute = true });
            return Task.CompletedTask;
        });
        _ = RefreshAsync();
    }

    private static bool IsLocal(string path) => Path.IsPathFullyQualified(path) &&
        !path.StartsWith('\\') && !path.StartsWith('/') &&
        new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed &&
        Directory.Exists(path) && !LibraryIO.IsLink(path);

    private bool Current(NoteModel note) => note.LibraryPath == _data.LibraryPath;
    private ICommand Command(Func<NoteModel?, Task> action) => new RelayCommand(async p =>
    {
        var note = p as NoteModel;
        if (note != null && !Current(note)) return;
        try { await action(note); }
        catch (Exception)
        {
            Status = "操作未完成，请检查写入权限、空间或版本冲突。";
            MessageBox.Show(Status + "\n若另一窗口已修改笔记，请重新打开并检查历史版本或 conflicts 文件夹。",
                "FlashNote", MessageBoxButton.OK, MessageBoxImage.Warning);
            _data.InvalidateCache();
            await RefreshAsync();
        }
    });

    private ICommand Edit(Action<NoteModel> change) => Command(async n =>
    {
        if (n is not { IsDeleted: false }) return;
        var updated = n.Copy();
        change(updated);
        await _data.UpdateNoteAsync(updated);
        await RefreshAsync();
    });

    private Task ResizeText(int delta)
    {
        _config.NoteFontSize = Math.Clamp(NoteFontSize + delta, 10, 30);
        _config.SaveConfig();
        RefreshFontSize();
        return Task.CompletedTask;
    }
    public void RefreshFontSize() { Changed(nameof(NoteFontSize)); UpdateReminder(); }

    private void DraftChanged()
    {
        _draftDirty = true;
        _draftTimer.Stop();
        _draftTimer.Start();
        UpdateReminder();
    }

    private void UpdateReminder()
    {
        _reminder = _config.EnableReminders ? ReminderParser.Parse(InputText, SelectedDate, DateTime.Now) : null;
        Changed(nameof(ReminderPreview));
    }

    public bool FlushDraft()
    {
        _draftTimer.Stop();
        if (!_draftDirty) return true;
        try
        {
            QuickDraftStore.Save(_libraryId, new(InputText, SelectedDate));
            _draftDirty = false;
            return true;
        }
        catch { Status = "本地草稿未保存，请检查磁盘权限。"; return false; }
    }

    private void LoadDraft()
    {
        _libraryId = _config.CurrentLibraryId;
        _lastTag = "";
        QuickDraft? draft = null;
        try { draft = QuickDraftStore.Load(_libraryId); }
        catch { Status = "未能读取加密草稿。"; }
        _inputText = draft?.Text ?? "";
        _selectedDate = draft?.Date;
        Changed(nameof(InputText));
        Changed(nameof(SelectedDate));
        Changed(nameof(SelectedDateText));
        UpdateReminder();
    }

    public void SelectCategory(string category, bool clearSearch = false)
    {
        CurrentCategory = category;
        CurrentFilterDate = null;
        Changed(nameof(CurrentFilterDate));
        if (clearSearch) { _searchText = ""; Changed(nameof(SearchText)); }
        _ = RefreshAsync();
    }

    public Task ReloadForLibrarySwitchAsync()
    {
        SetUndo(null);
        Status = "";
        Notes = [];
        RecentNotes = [];
        Categories = [];
        Changed(nameof(Notes));
        Changed(nameof(RecentNotes));
        Changed(nameof(Categories));
        LoadDraft();
        return RefreshAfterQuickEditAsync(true);
    }

    public Task RefreshAfterQuickEditAsync(bool fromQuickCreate)
    {
        if (fromQuickCreate)
        {
            CurrentFilterDate = null;
            CurrentCategory = "全部";
            _searchText = "";
            Changed(nameof(CurrentFilterDate));
            Changed(nameof(SearchText));
        }
        return RefreshAsync();
    }

    public async Task RefreshAsync(bool searchOnly = false)
    {
        int request = ++_refreshVersion;
        try
        {
            if (searchOnly) await Task.Delay(150);
            if (request != _refreshVersion) return;
            if (!searchOnly)
            {
                var tags = await _data.GetDynamicTagsAsync();
                if (request != _refreshVersion) return;
                Categories = ["全部","今天","逾期","明天","归档","回收站","所有笔记", .. tags];
                Changed(nameof(Categories));
                if (!Categories.Contains(CurrentCategory)) CurrentCategory = "全部";
                var today = await _data.GetTodayPendingNotesAsync(5);
                if (request != _refreshVersion) return;
                RecentNotes = today;
                Changed(nameof(RecentNotes));
            }
            var notes = await _data.SearchNotesAsync(SearchText, CurrentCategory, CurrentFilterDate, CurrentSortMode);
            if (request != _refreshVersion) return;
            Notes = notes;
            Changed(nameof(Notes));
        }
        catch { if (request == _refreshVersion) Status = "笔记加载失败，请检查库目录权限。"; }
    }

    private async Task SubmitAsync()
    {
        if (IsSubmitting) return;
        var text = InputText;
        var selectedDate = SelectedDate;
        if (string.IsNullOrWhiteSpace(text)) { RequestClose?.Invoke(); return; }
        IsSubmitting = true;
        try
        {
            var tag = NoteTags.Extract(text).FirstOrDefault();
            var content = tag == null && _config.InheritTag && _lastTag.Length != 0 ? $"{_lastTag} {text}" : text;
            var note = new NoteModel
            {
                Content = content, LibraryPath = _data.LibraryPath,
                ImageName = ImageService.FirstLocalImage(content, _data.LibraryPath),
                TargetDate = _config.EnableReminders ? _reminder ?? SelectedDate : SelectedDate
            };
            await _data.AddNoteAsync(note);
            if (tag != null) _lastTag = tag;
            if (InputText == text && SelectedDate == selectedDate)
            {
                InputText = "";
                SelectedDate = null;
                FlushDraft();
                RequestClose?.Invoke();
            }
            await RefreshAfterQuickEditAsync(true);
        }
        finally { IsSubmitting = false; }
    }

    private void SetUndo(string? id) { _deletedId = id; Changed(nameof(CanUndo)); }
    private async Task RestoreAsync(string? id)
    {
        if (id == null) return;
        await _data.RestoreNoteAsync(id);
        if (_deletedId == id) SetUndo(null);
        Status = "笔记已恢复";
        await RefreshAsync();
    }

    private async Task HistoryAsync(NoteModel? note)
    {
        if (note == null) return;
        var files = await _data.GetHistoryAsync(note.Id);
        if (!Current(note)) return;
        if (files.Count == 0) { Status = "这条笔记还没有历史版本"; return; }
        var entries = files.Select(path => new ReviewItem(File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss.fff"),
            "", path, Path.Combine(note.LibraryPath, "Notes", note.Id + ".md"))).ToArray();
        var dialog = new ReviewWindow(Application.Current.Windows.OfType<ManagerWindow>().First(),
            "笔记历史版本", "恢复后会保留当前版本。请选择要恢复的记录。", entries, "恢复所选版本", left: "历史记录", right: "当前笔记");
        if (dialog.ShowDialog() != true || !Current(note)) return;
        await _data.RestoreHistoryAsync(note.Id, files[dialog.Index]);
        Status = "已恢复历史版本";
        await RefreshAsync();
    }
}
