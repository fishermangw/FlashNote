using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using FlashNote.Models;
using FlashNote.Services;

namespace FlashNote;

public partial class SimpleNoteEditorWindow : Window, System.ComponentModel.INotifyPropertyChanged
{
    private readonly IDataService _dataService;
    private readonly bool _isNew;
    private readonly Func<Task>? _onSavedAsync;
    private readonly NoteModel _note;
    private readonly DispatcherTimer _autosaveTimer;
    private string _noteContent;
    private bool _isSavedNewNote;
    private bool _isClosing;
    private bool _isAutosaveRunning;
    private bool _hasPendingAutosave;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string WindowTitle => _isNew ? "新建便签" : "编辑便签";

    public string NoteContent
    {
        get => _noteContent;
        set
        {
            _noteContent = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(NoteContent)));
        }
    }

    public SimpleNoteEditorWindow(NoteModel note, IDataService dataService, bool isNew, Func<Task>? onSavedAsync)
    {
        InitializeComponent();
        _note = note;
        _dataService = dataService;
        _isNew = isNew;
        _onSavedAsync = onSavedAsync;
        _noteContent = note.Content;

        _isSavedNewNote = isNew && !string.IsNullOrWhiteSpace(note.Content);
        _autosaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(260)
        };
        _autosaveTimer.Tick += OnAutosaveTick;

        DataContext = this;
        Loaded += (_, _) =>
        {
            EditorTextBox.Focus();
            EditorTextBox.CaretIndex = EditorTextBox.Text?.Length ?? 0;
        };
    }

    private void OnEditorTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_isClosing) return;

        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }

    private async void OnAutosaveTick(object? sender, EventArgs e)
    {
        _autosaveTimer.Stop();
        await SaveAsync(triggerRefresh: !_isSavedNewNote);
    }

    private async Task SaveAsync(bool triggerRefresh)
    {
        if (_isAutosaveRunning)
        {
            _hasPendingAutosave = true;
            return;
        }

        _isAutosaveRunning = true;
        try
        {
            _note.Content = NoteContent ?? string.Empty;
            _note.CreatedAt = _isNew ? DateTime.Now : _note.CreatedAt;
            _note.Category = string.IsNullOrWhiteSpace(_note.Category) ? "全部" : _note.Category;

            if (_isNew)
            {
                if (string.IsNullOrWhiteSpace(_note.Content))
                {
                    return;
                }

                if (!_isSavedNewNote)
                {
                    await _dataService.AddNoteAsync(_note);
                    _isSavedNewNote = true;
                    triggerRefresh = true;
                }
                else
                {
                    await _dataService.UpdateNoteAsync(_note);
                }
            }
            else
            {
                await _dataService.UpdateNoteAsync(_note);
            }

            if (triggerRefresh && _onSavedAsync != null)
            {
                await _onSavedAsync.Invoke();
            }
        }
        finally
        {
            _isAutosaveRunning = false;
        }

        if (_hasPendingAutosave)
        {
            _hasPendingAutosave = false;
            await SaveAsync(triggerRefresh: false);
        }
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        await CloseWithSaveAsync();
    }

    private async void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        e.Handled = true;
        await CloseWithSaveAsync();
    }

    private async Task CloseWithSaveAsync()
    {
        if (_isClosing) return;
        _isClosing = true;

        _autosaveTimer.Stop();
        await SaveAsync(triggerRefresh: true);

        DialogResult = true;
        Close();
    }

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _ = CloseWithSaveAsync();
        }
    }
}
