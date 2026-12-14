using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FlashNote.Models;
using FlashNote.Services;

namespace FlashNote;

public partial class SimpleNoteEditorWindow : Window
{
    private readonly NoteEditSession _session;
    private readonly Func<Task>? _onSavedAsync;
    private Task<bool>? _closing;
    private bool _allowClose;

    public SimpleNoteEditorWindow(NoteModel note, IDataService dataService, bool isNew, Func<Task>? onSavedAsync)
    {
        InitializeComponent();
        WindowTitle.Text = isNew ? "新建便签" : "编辑便签";
        _session = new NoteEditSession(note, dataService, isNew, EditorTextBox, Status);
        _onSavedAsync = onSavedAsync;
        Loaded += (_, _) =>
        {
            EditorTextBox.Focus();
            EditorTextBox.CaretIndex = EditorTextBox.Text.Length;
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_allowClose || e.Cancel) return;
        e.Cancel = true;
        if (_closing == null) Dispatcher.InvokeAsync(SaveAndCloseAsync);
    }

    public Task<bool> SaveAndCloseAsync() => _closing ??= CloseCoreAsync();

    private async Task<bool> CloseCoreAsync()
    {
        await Task.Yield();
        EditorTextBox.IsReadOnly = true;
        if (!await _session.FinishAsync(this))
        {
            EditorTextBox.IsReadOnly = false;
            _closing = null;
            return false;
        }

        if (_session.HasSavedChanges && _onSavedAsync != null)
        {
            try { await _onSavedAsync(); }
            catch (Exception)
            {
                MessageBox.Show(this, "便签已保存，列表刷新失败。请重新打开管理窗口。", "便签");
            }
        }
        _allowClose = true;
        Close();
        return true;
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e) => await SaveAndCloseAsync();

    private async void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        e.Handled = true;
        await SaveAndCloseAsync();
    }

    private async void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            await SaveAndCloseAsync();
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
        {
            e.Handled = true;
            await _session.FlushAsync();
        }
        else if (_closing == null && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V)
        {
            e.Handled = ImageService.TryPasteImage(this, EditorTextBox, _session.Note.LibraryPath);
        }
    }
}

// 两个编辑器共享保存流程。单独的草稿避免修改列表缓存，写入期间继续输入不会改变正在写入的快照。
internal sealed class NoteEditSession
{
    private readonly IDataService _data;
    private readonly TextBox _editor;
    private readonly TextBlock _status;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly SemaphoreSlim _writes = new(1, 1);
    private bool _isNew;
    private string _savedText;
    private bool _failed;
    private bool _conflict;

    public NoteModel Note { get; private set; }
    public bool HasSavedChanges { get; private set; }

    public NoteEditSession(NoteModel note, IDataService data, bool isNew, TextBox editor, TextBlock status)
    {
        Note = note.Copy();
        _data = data;
        _editor = editor;
        _status = status;
        _isNew = isNew;
        if (isNew) Note.LibraryPath = data.LibraryPath;
        _editor.Text = Note.Content;
        _savedText = isNew ? string.Empty : _editor.Text;
        _timer.Tick += async (_, _) => await FlushAsync();
        _editor.TextChanged += (_, _) =>
        {
            if (_failed) return;
            _status.Text = "待保存";
            _timer.Stop();
            _timer.Start();
        };
    }

    public async Task<bool> FlushAsync()
    {
        _timer.Stop();
        await _writes.WaitAsync();
        try
        {
            var text = _editor.Text;
            if (text == _savedText || (_isNew && string.IsNullOrWhiteSpace(text)))
            {
                _failed = _conflict = false;
                _status.Text = _isNew ? "" : "已保存";
                return true;
            }

            _status.Text = "保存中…";
            if (_conflict)
            {
                _status.Text = "保存冲突 · 关闭时可另存";
                return false;
            }
            var pending = Note.Copy();
            pending.Content = text;
            if (!StringComparer.OrdinalIgnoreCase.Equals(pending.LibraryPath, _data.LibraryPath))
                throw new IOException("笔记库已切换。");

            // 只在正文图片引用发生变化时更新封面，保留仅有旧版封面字段的笔记。
            if (text.Contains("![") || _savedText.Contains("!["))
                pending.ImageName = ImageService.FirstLocalImage(text, pending.LibraryPath);

            if (_isNew) await _data.AddNoteAsync(pending);
            else await _data.UpdateNoteAsync(pending);

            _isNew = false;
            _failed = false;
            _savedText = text;
            Note = pending;
            HasSavedChanges = true;
            _status.Text = _editor.Text == text ? "已保存" : "待保存";
            return true;
        }
        catch (NoteConflictException)
        {
            _failed = _conflict = true;
            _timer.Stop();
            _status.Text = "保存冲突 · 关闭时可另存";
            return false;
        }
        catch (Exception)
        {
            _failed = true;
            _timer.Stop();
            _status.Text = "未保存 · Ctrl+S 重试";
            return false;
        }
        finally
        {
            _writes.Release();
        }
    }

    public async Task<bool> FinishAsync(Window owner)
    {
        if (await FlushAsync()) return true;
        if (!owner.IsVisible) owner.Show();
        owner.Activate();
        if (_conflict)
        {
            var result = MessageBox.Show(owner,
                "原便签已发生变化，未覆盖原文件。是否将当前草稿另存为一条新便签？选择“否”将继续编辑。",
                "保存冲突", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (result != MessageBoxResult.Yes) return false;
            var original = Note;
            Note = new NoteModel
            {
                LibraryPath = original.LibraryPath, TargetDate = original.TargetDate,
                ImageName = original.ImageName, LinkedFolderPath = original.LinkedFolderPath,
                Category = original.Category, IsPinned = original.IsPinned
            };
            _conflict = false;
            _isNew = true;
            _savedText = string.Empty;
            if (await FlushAsync()) return true;
        }
        MessageBox.Show(owner,
            "未能保存。请检查笔记库、写入权限和版本冲突。草稿仍在编辑器中，可复制内容或按 Ctrl+S 重试。",
            "未保存的便签", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }
}
