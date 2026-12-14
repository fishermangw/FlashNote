using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Documents;
using FlashNote.Models;
using FlashNote.Services;
using Markdig.Renderers;
using Markdig.Renderers.Wpf;
using Markdig.Syntax.Inlines;

namespace FlashNote;

public partial class StickyNoteWindow : Window, INotifyPropertyChanged
{
    private readonly NoteEditSession _session;
    private readonly Action? _onClosedCallback;
    private bool _isEditing;
    private bool _locked;
    private bool _folded;
    private bool _allowClose;
    private Task<bool>? _closing;
    private Brush _dockLampBrush = Brushes.Transparent;

    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsEditing { get => _isEditing; set => SetEditing(value); }
    public bool IsNotEditing => !_isEditing;
    public Brush DockLampBrush
    {
        get => _dockLampBrush;
        private set
        {
            _dockLampBrush = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DockLampBrush)));
        }
    }

    public bool ShowDockLamp => _isDocked || _folded;
    public NoteModel Note => _session.Note;

    public string NoteTitle
    {
        get
        {
            var text = NoteEditor.Text;
            var end = text.IndexOfAny(new[] { '\n', '\r' });
            var title = (end < 0 ? text : text[..end]).TrimStart('#', ' ').Trim();
            return string.IsNullOrWhiteSpace(title) ? "便签" : title;
        }
    }

    public StickyNoteWindow(NoteModel note, IDataService dataService, Action? onClosedCallback = null)
    {
        InitializeComponent();
        _session = new NoteEditSession(note, dataService, false, NoteEditor, Status);
        _onClosedCallback = onClosedCallback;
        DataContext = this;
        NoteEditor.TextChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoteTitle)));
        RefreshPreview();
        UpdateDockLamp();
        UpdateToggleButton();
        Loaded += (_, _) =>
        {
            PlayPopAnimation();
            if (_isEditing) NoteEditor.Focus();
        };
        LocationChanged += OnLocationChanged;
        MouseEnter += OnWindowMouseEnter;
        MouseLeave += OnWindowMouseLeave;
        MouseMove += OnWindowMouseMove;
        MouseLeftButtonUp += OnWindowMouseLeftButtonUp;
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
        // 避免在 OnClosing 内重入 Close，也让并发的退出、切库请求等待同一次保存。
        await Task.Yield();
        IsEnabled = false;
        if (!await _session.FinishAsync(this))
        {
            IsEnabled = true;
            _closing = null;
            if (_folded) SetFolded(false);
            _locked = false;
            LockItem.IsChecked = false;
            UpdateResizeMode();
            SetEditing(true);
            return false;
        }

        _allowClose = true;
        Close();
        if (_session.HasSavedChanges) _onClosedCallback?.Invoke();
        return true;
    }

    private void OnOptionsClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu is ContextMenu menu)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnOpacityClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && int.TryParse(item.Tag?.ToString(), out var percent))
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = Math.Clamp(percent / 100d, .55, 1);
        }
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        _locked = ((MenuItem)sender).IsChecked;
        if (_locked && IsEditing) SetEditing(false);
        UpdateToggleButton();
        UpdateResizeMode();
    }

    private void OnToggleFold(object sender, RoutedEventArgs e) => SetFolded(!_folded);

    private void SetFolded(bool folded)
    {
        if (folded && !_isDocked) _restoredHeight = Math.Max(100, ActualHeight);
        _folded = folded;
        FoldButton.Content = folded ? "+" : "−";
        FoldButton.ToolTip = folded ? "展开" : "折叠";
        ContentGrid.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowDockLamp)));
        AnimateHeight(folded ? DockHeight : _restoredHeight);
        UpdateResizeMode();
    }

    private void UpdateResizeMode() =>
        ResizeMode = _locked || _folded || _isDocked ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;

    private bool _isDocked;
    private double _restoredHeight = 500;
    private double _restoredWidth = 400;
    private const double DockHeight = 54;
    private const double DockWidth = 300;
    private bool _isDragging;
    private System.Drawing.Point _dragStartScreenPos;
    private Point _windowStartPos;

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        if (_isDragging || _locked || _folded || Left <= -32000) return;
        var snapped = SnapTop(Top);
        if (snapped != Top) Top = snapped;
    }

    private double SnapTop(double top)
    {
        var workTop = WpfScreenHelper.Screen.GetScreenFrom(this).WorkingArea.Top;
        var docked = top < workTop + (_isDocked ? 54 : 30);
        if (_isDocked != docked)
        {
            if (docked)
            {
                _restoredHeight = Math.Max(100, Height);
                _restoredWidth = Width;
            }
            _isDocked = docked;
            UpdateResizeMode();
            AnimateDimension(WidthProperty, docked ? DockWidth : _restoredWidth);
            AnimateHeight(docked && !IsEditing ? DockHeight : _restoredHeight);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowDockLamp)));
            UpdateDockLamp();
        }

        return docked ? workTop - 10 : top;
    }

    private void StartDrag(MouseButtonEventArgs e)
    {
        if (_locked || e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        _dragStartScreenPos = System.Windows.Forms.Cursor.Position;
        _windowStartPos = new Point(Left, Top);
        _isDragging = CaptureMouse();
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        if (e.LeftButton != MouseButtonState.Pressed || !IsMouseCaptured)
        {
            _isDragging = false;
            ReleaseMouseCapture();
            return;
        }

        var pointer = System.Windows.Forms.Cursor.Position;
        var dpi = VisualTreeHelper.GetDpi(this);
        var top = _windowStartPos.Y + (pointer.Y - _dragStartScreenPos.Y) / dpi.DpiScaleY;
        Left = _windowStartPos.X + (pointer.X - _dragStartScreenPos.X) / dpi.DpiScaleX;
        Top = _folded ? top : SnapTop(top);
    }

    private void OnWindowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();
    }

    private void OnWindowMouseEnter(object sender, MouseEventArgs e)
    {
        if (_isDocked && !_folded) AnimateHeight(_restoredHeight);
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        if (_isDocked && !_folded && !IsEditing) AnimateHeight(DockHeight);
    }

    private void AnimateHeight(double height) => AnimateDimension(HeightProperty, height);

    private void AnimateDimension(DependencyProperty property, double target)
    {
        var from = (double)GetValue(property);
        SetCurrentValue(property, target);
        BeginAnimation(property, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    private void UpdateDockLamp()
    {
        if (!Note.TargetDate.HasValue || Note.IsDone)
        {
            DockLampBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#66C18C"));
            return;
        }

        var target = Note.TargetDate.Value.Date;
        var today = DateTime.Today;

        if (target < today)
        {
            DockLampBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF6A6A"));
        }
        else if (target == today)
        {
            DockLampBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F2C94C"));
        }
        else if (target == today.AddDays(1))
        {
            DockLampBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#5DADEC"));
        }
        else
        {
            DockLampBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#66C18C"));
        }
    }


    // 通过 Markdown 语法树处理图片，包括引用式链接。任何原始 URL 都不会交给 WPF 图片解码器。
    private sealed class LocalImageRenderer(string libraryPath) : WpfObjectRenderer<LinkInline>
    {
        private int _imagesRendered;

        protected override void Write(WpfRenderer renderer, LinkInline link)
        {
            if (!link.IsImage)
            {
                renderer.WriteChildren(link);
                return;
            }

            if (_imagesRendered++ < 30 && ImageService.GetFullPath(link.Url, libraryPath) is string path)
            {
                try
                {
                    using var file = File.OpenRead(path);
                    var frame = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if ((long)frame.PixelWidth * frame.PixelHeight > 32_000_000)
                        throw new InvalidDataException();
                    var width = frame.PixelWidth;
                    var height = frame.PixelHeight;
                    file.Position = 0;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    if (height > width) bitmap.DecodePixelHeight = Math.Min(height, 720);
                    else bitmap.DecodePixelWidth = Math.Min(width, 720);
                    bitmap.StreamSource = file;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    var image = new Image { Source = bitmap, MaxWidth = 240, MaxHeight = 280, Stretch = Stretch.Uniform };
                    renderer.WriteInline(new InlineUIContainer(image));
                    return;
                }
                catch (Exception)
                {
                    // 无效图片不影响其余正文预览。
                }
            }
            renderer.WriteText("[图片不可用]");
        }
    }

    private sealed class PlainAutoLinkRenderer : WpfObjectRenderer<AutolinkInline>
    {
        protected override void Write(WpfRenderer renderer, AutolinkInline link) => renderer.WriteText(link.Url);
    }

    private void RefreshPreview()
    {
        var source = NoteEditor.Text;
        if (source.Length > ImageService.MaxPreviewLength)
        {
            NoteViewer.Document = new FlowDocument(new Paragraph(new Run(
                source[..ImageService.MaxPreviewLength] + "…（长文已截断预览，请进入编辑查看完整内容）")));
            return;
        }
        try
        {
            if (!source.Contains("![") && Note.FullPath is string cover)
                source += $"\n\n![image](<../images/{Path.GetFileName(cover)}>)";
            var pipeline = ImageService.PreviewPipeline;
            var renderer = new WpfRenderer();
            pipeline.Setup(renderer);
            renderer.ObjectRenderers.Insert(0, new LocalImageRenderer(Note.LibraryPath));
            renderer.ObjectRenderers.Insert(0, new PlainAutoLinkRenderer());
            renderer.Render(Markdig.Markdown.Parse(source, pipeline));
            NoteViewer.Document = renderer.Document;
        }
        catch (Exception)
        {
            NoteViewer.Document = new FlowDocument(new Paragraph(new Run(source)));
        }
    }

    private void OnToggleModeClick(object sender, RoutedEventArgs e)
    {
        if (_locked) return;
        if (_folded) SetFolded(false);
        SetEditing(!IsEditing);
    }

    private void SetEditing(bool editing)
    {
        _isEditing = editing;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditing)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNotEditing)));
        UpdateToggleButton();
        if (editing)
        {
            if (_isDocked) AnimateHeight(_restoredHeight);
            NoteEditor.Focus();
            NoteEditor.CaretIndex = NoteEditor.Text.Length;
        }
        else
        {
            RefreshPreview();
        }
    }

    private void UpdateToggleButton()
    {
        ModeToggleBtn.IsEnabled = !_locked;
        ModeToggleBtn.Content = _locked ? "锁" : IsEditing ? "☷" : "✎";
        ModeToggleBtn.ToolTip = _locked ? "已锁定，请在便签选项中解锁" : IsEditing ? "切换到阅读模式" : "切换到编辑模式";
    }

    private async void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.V)
            e.Handled = ImageService.TryPasteImage(this, NoteEditor, Note.LibraryPath);
        else if (e.Key == Key.S)
        {
            e.Handled = true;
            await _session.FlushAsync();
        }
    }

    private void OnInsertImageFromMenu(object sender, RoutedEventArgs e) =>
        ImageService.TryPasteImage(this, NoteEditor, Note.LibraryPath);

    // --- Markdown 语法快捷插入 ---

    private void OnInsertBold(object sender, RoutedEventArgs e)
    {
        WrapSelectedText("**", "**", "加粗文本");
    }

    private void OnInsertItalic(object sender, RoutedEventArgs e)
    {
        WrapSelectedText("*", "*", "斜体文本");
    }

    private void OnInsertH1(object sender, RoutedEventArgs e)
    {
        InsertLinePrefix("# ");
    }

    private void OnInsertH2(object sender, RoutedEventArgs e)
    {
        InsertLinePrefix("## ");
    }

    private void OnInsertH3(object sender, RoutedEventArgs e)
    {
        InsertLinePrefix("### ");
    }

    private void OnInsertQuote(object sender, RoutedEventArgs e)
    {
        InsertLinePrefix("> ");
    }

    private void OnInsertCodeBlock(object sender, RoutedEventArgs e)
    {
        string selected = NoteEditor.SelectedText;
        if (!string.IsNullOrEmpty(selected))
        {
            string replacement = $"```\n{selected}\n```";
            int start = NoteEditor.SelectionStart;
            NoteEditor.Text = NoteEditor.Text.Remove(start, NoteEditor.SelectionLength).Insert(start, replacement);
            NoteEditor.CaretIndex = start + replacement.Length;
        }
        else
        {
            InsertTextAtCaret("```\n代码\n```");
        }
        UpdateBinding();
    }

    private void OnInsertLink(object sender, RoutedEventArgs e)
    {
        string selected = NoteEditor.SelectedText;
        if (!string.IsNullOrEmpty(selected))
        {
            string replacement = $"[{selected}](url)";
            int start = NoteEditor.SelectionStart;
            NoteEditor.Text = NoteEditor.Text.Remove(start, NoteEditor.SelectionLength).Insert(start, replacement);
            // 选中 "url" 方便替换
            NoteEditor.CaretIndex = start + replacement.Length - 1;
        }
        else
        {
            InsertTextAtCaret("[链接文本](url)");
        }
        UpdateBinding();
    }

    // --- 辅助方法 ---

    private void InsertTextAtCaret(string text)
    {
        int caretIndex = NoteEditor.CaretIndex;
        NoteEditor.Text = NoteEditor.Text.Insert(caretIndex, text);
        NoteEditor.CaretIndex = caretIndex + text.Length;
        UpdateBinding();
    }

    private void WrapSelectedText(string before, string after, string placeholder)
    {
        string selected = NoteEditor.SelectedText;
        string content = string.IsNullOrEmpty(selected) ? placeholder : selected;
        string wrapped = before + content + after;
        
        int start = NoteEditor.SelectionStart;
        int len = NoteEditor.SelectionLength;
        
        if (len > 0)
        {
            NoteEditor.Text = NoteEditor.Text.Remove(start, len).Insert(start, wrapped);
        }
        else
        {
            NoteEditor.Text = NoteEditor.Text.Insert(start, wrapped);
        }
        
        // 选中内容部分方便编辑
        NoteEditor.CaretIndex = start + before.Length + content.Length;
        NoteEditor.Select(start + before.Length, content.Length);
        UpdateBinding();
    }

    private void InsertLinePrefix(string prefix)
    {
        int caretIndex = NoteEditor.CaretIndex;
        string text = NoteEditor.Text;
        
        // 找到当前行的开始位置
        int lineStart = caretIndex == 0 ? 0 : text.LastIndexOf('\n', caretIndex - 1) + 1;
        
        NoteEditor.Text = text.Insert(lineStart, prefix);
        NoteEditor.CaretIndex = caretIndex + prefix.Length;
        UpdateBinding();
    }

    private void UpdateBinding()
    {
        var binding = NoteEditor.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty);
        binding?.UpdateSource();
    }

    // --- 窗口交互 ---

    private void OnHeaderDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (!_locked) SetFolded(!_folded);
        }
        else if (e.ButtonState == MouseButtonState.Pressed)
        {
            StartDrag(e);
        }
    }

    private void OnViewerLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            OnToggleModeClick(sender, e);
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 非编辑模式下整个窗口可拖动
        if (!IsEditing && e.LeftButton == MouseButtonState.Pressed)
        {
            StartDrag(e);
        }
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e) => await SaveAndCloseAsync();

    private void PlayPopAnimation()
    {
        var fadeAnim = new DoubleAnimation(0, Opacity, TimeSpan.FromMilliseconds(200)) { FillBehavior = FillBehavior.Stop };
        var scaleAnim = new DoubleAnimation(0.3, 1.0, TimeSpan.FromMilliseconds(600))
        {
            EasingFunction = new ElasticEase 
            { 
                EasingMode = EasingMode.EaseOut, 
                Oscillations = 1,
                Springiness = 6
            }
        };

        this.BeginAnimation(Window.OpacityProperty, fadeAnim);
        WindowScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, scaleAnim);
        WindowScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, scaleAnim);
    }
}
