using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Documents;
using FlashNote.Models;
using FlashNote.Services;
using System.Text.RegularExpressions;

namespace FlashNote;

public partial class StickyNoteWindow : Window, System.ComponentModel.INotifyPropertyChanged
{
    private readonly NoteModel _note;
    private readonly IDataService _dataService;
    private bool _isEditing = false; // 默认阅读模式
    private Action? _onClosedCallback; // 关闭时通知主界面刷新
    private string _renderText = string.Empty;
    private System.Windows.Media.Brush _dockLampBrush = new SolidColorBrush(Colors.Transparent);

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public bool IsEditing
    {
        get => _isEditing;
        set 
        { 
            _isEditing = value; 
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsEditing))); 
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsNotEditing))); 

            if (_isDocked)
            {
                AnimateHeight(_isEditing ? _restoredHeight : DockHeight);
            }

            UpdateToggleButton();
        }
    }

    public bool IsNotEditing => !_isEditing;

    public string RenderText
    {
        get => _renderText;
        set { _renderText = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(RenderText))); }
    }

    public System.Windows.Media.Brush DockLampBrush
    {
        get => _dockLampBrush;
        set
        {
            _dockLampBrush = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(DockLampBrush)));
        }
    }

    public bool ShowDockLamp => _isDocked;

    public string NoteTitle
    {
        get 
        {
            if (string.IsNullOrWhiteSpace(_note.Content)) return "Note";
            // 获取第一行作为标题
            var idx = _note.Content.IndexOf('\n');
            var firstLine = (idx >= 0 ? _note.Content.Substring(0, idx) : _note.Content).Trim();
            // 移除 Markdown 标记 (简单的 # removal)
            firstLine = firstLine.TrimStart('#', ' ').Trim();
            return string.IsNullOrEmpty(firstLine) ? "Note" : firstLine;
        }
    }

    // 绑定用属性（避免与 ContentControl.Content 冲突）
    public string NoteContent
    {
        get => _note.Content;
        set 
        { 
            _note.Content = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(NoteContent)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(NoteTitle)));
            UpdateRenderText();
        }
    }

    public NoteModel Note => _note;

    public StickyNoteWindow(NoteModel note, IDataService dataService, Action? onClosedCallback = null)
    {
        InitializeComponent();
        _note = note;
        _dataService = dataService;
        _onClosedCallback = onClosedCallback;
        
        this.DataContext = this;
        
        UpgradeLegacyImage(); // 升级旧版图片数据到 Markdown
        UpdateRenderText();
        UpdateDockLamp();
        UpdateToggleButton();
        
        // 监听 Model 外部变化
        _note.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(NoteModel.Content))
            {
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(NoteContent)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(NoteTitle)));
                UpdateRenderText();
            }

            if (e.PropertyName == nameof(NoteModel.TargetDate) || e.PropertyName == nameof(NoteModel.IsDone))
            {
                UpdateDockLamp();
            }
        };

        this.Loaded += (s, e) => 
        {
            PlayPopAnimation();
            if (IsEditing) NoteEditor.Focus();
        };

        // 窗口大小改变时约束图片尺寸
        ContentGrid.SizeChanged += (s, e) => ConstrainImageSizes();

        // 关闭时通知主界面刷新 (先保存)
        this.Closed += async (s, e) => 
        {
            await _dataService.UpdateNoteAsync(_note);
            _onClosedCallback?.Invoke();
        };

        // --- Phase 2: Magnet Docking ---
        // --- Phase 2: Magnet Docking ---
        this.LocationChanged += OnLocationChanged;
        this.MouseEnter += OnWindowMouseEnter;
        this.MouseLeave += OnWindowMouseLeave;
        
        // Manual Drag Handlers
        this.MouseMove += OnWindowMouseMove;
        this.MouseLeftButtonUp += OnWindowMouseLeftButtonUp;
    }

    // --- Magnet Docking Logic ---
    private bool _isDocked = false;
    private double _restoredHeight = 500;
    private double _restoredWidth = 400;
    private const double DockThreshold = 30; // Increased Sensitivity
    private const double DockHeight = 54; 
    private const double DockWidth = 300; // Locked width 300
    private const double WindowMargin = 10;
    
    // Manual Drag State
    private bool _isDragging = false;
    private System.Drawing.Point _dragStartScreenPos;
    private System.Windows.Point _windowStartPos;

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        // Disable automatic Logic while dragging manually to prevent fighting
        if (_isDragging) return;
        
        // Logic for programmatic moves or other triggers
        CheckDockState(this.Top);
    }

    private void CheckDockState(double top)
    {
         if (this.Left <= -32000) return;

        if (top < DockThreshold && !_isDocked)
        {
            _isDocked = true;
            _restoredHeight = this.Height < 100 ? 500 : this.Height;
            _restoredWidth = this.Width < 100 ? 400 : this.Width;
            
            // Snap visual if NOT dragging (if dragging, MouseMove handles it)
            if (!_isDragging) this.Top = -WindowMargin;
            
            AnimateDimensions(DockWidth, DockHeight);
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowDockLamp)));
            UpdateDockLamp();
        }
        else if (top > (DockHeight - WindowMargin) + 5 && _isDocked)
        {
            _isDocked = false;
            // Undock: Keep the DockWidth (300), restore Height
            AnimateHeight(_restoredHeight);
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowDockLamp)));
        }
    }

    private void StartDrag(MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _isDragging = true;
            _dragStartScreenPos = System.Windows.Forms.Cursor.Position;
            _windowStartPos = new System.Windows.Point(this.Left, this.Top);
            this.CaptureMouse();
        }
    }

    private void OnWindowMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDragging)
        {
            var currentScreenPos = System.Windows.Forms.Cursor.Position;
            double diffX = currentScreenPos.X - _dragStartScreenPos.X;
            double diffY = currentScreenPos.Y - _dragStartScreenPos.Y;

            double newLeft = _windowStartPos.X + diffX;
            double newTop = _windowStartPos.Y + diffY;

            // Apply Magnet Logic during drag
            if (newTop < DockThreshold)
            {
                // Snap to top
                newTop = -WindowMargin;
                if (!_isDocked)
                {
                    _isDocked = true;
                    // Save dimensions if we weren't already docked? 
                    // Need to be careful not to save docked dimensions.
                     if (this.Height > 100) _restoredHeight = this.Height;
                     if (this.Width > 200 && Math.Abs(this.Width - DockWidth) > 1) _restoredWidth = this.Width;

                     AnimateDimensions(DockWidth, DockHeight);
                     PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowDockLamp)));
                     UpdateDockLamp();
                }
            }
            else
            {
                // Undock threshold
                if (_isDocked && newTop > (DockHeight - WindowMargin) + 10)
                {
                    _isDocked = false;
                    // Undock: Keep DockWidth (300) to prevent flicker, Restore Height
                    AnimateHeight(_restoredHeight);
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowDockLamp)));
                }
            }

            this.Left = newLeft;
            this.Top = newTop;
        }
    }

    private void OnWindowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            this.ReleaseMouseCapture();
        }
    }


    private void OnWindowMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDocked)
        {
            // Expand (Restore Height ONLY, Keep Width Locked)
            AnimateHeight(_restoredHeight);
            // Also bring to front just in case?
            this.Topmost = true;
        }
    }

    private void OnWindowMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDocked && !IsEditing)
        {
            // Collapse (Height ONLY)
            AnimateHeight(DockHeight);
        }
    }

    private void AnimateDimensions(double targetWidth, double targetHeight)
    {
        var duration = TimeSpan.FromMilliseconds(250);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };

        var animH = new DoubleAnimation(targetHeight, duration) { EasingFunction = ease };
        var animW = new DoubleAnimation(targetWidth, duration) { EasingFunction = ease };

        this.BeginAnimation(Window.HeightProperty, animH);
        this.BeginAnimation(Window.WidthProperty, animW);
    }

    private void AnimateHeight(double targetHeight)
    {
        var duration = TimeSpan.FromMilliseconds(250);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var anim = new DoubleAnimation(targetHeight, duration) { EasingFunction = ease };
        this.BeginAnimation(Window.HeightProperty, anim);
    }

    private void UpdateDockLamp()
    {
        if (!_note.TargetDate.HasValue || _note.IsDone)
        {
            DockLampBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#66C18C"));
            return;
        }

        var target = _note.TargetDate.Value.Date;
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


    // --- 模式切换 ---
    
    // ... (unchanged)

    // --- 图片路径处理 ---

    private void UpdateRenderText()
    {
        if (string.IsNullOrEmpty(_note.Content))
        {
            RenderText = "";
            return;
        }

        string imageFolder = ImageService.ImageFolder ?? "";
        
        // 构建绝对 file:// URI (用于 Markdig.Wpf 图片加载)
        string absImageFolder = imageFolder.Replace("\\", "/");
        if (!absImageFolder.EndsWith("/")) absImageFolder += "/";
        string fileUri = "file:///" + absImageFolder;

        string processed = _note.Content;
        
        // 1. Fix Line Breaks: Markdown requires double space or two newlines for a hard break. 
        // We replace single newline with double space + newline to enforce hard break.
        processed = processed.Replace("\r\n", "\n").Replace("\n", "  \n");

        // 2. Replace Markdown中的相对路径
        processed = processed.Replace("../images/", fileUri);
        
        // 3. 兼容旧数据：如果 ImageName 有值但内容中没有图片链接，追加图片
        if (!string.IsNullOrEmpty(_note.ImageName) 
            && !_note.Content.Contains("!["))
        {
            string imgName = _note.ImageName;
            // ImageName 可能是相对路径 ../images/xxx 或纯文件名
            if (imgName.StartsWith("../images/"))
                imgName = imgName.Substring("../images/".Length);
            
            string imgPath = fileUri + imgName;
            // 强制换行，确保图片独占一行（避免内联显示在文字右侧）
            processed += $"\n\n![image]({imgPath})";
        }
        
        RenderText = processed;
    }

    /// <summary>
    /// 约束阅读模式中图片的最大宽度，使其适应容器大小
    /// </summary>
    private void ConstrainImageSizes()
    {
        if (NoteViewer?.Document == null) return;
        
        // 统一固定宽度，适应 400px 窗口
        double maxWidth = 360;

        foreach (var block in NoteViewer.Document.Blocks)
        {
            if (block is BlockUIContainer container 
                && container.Child is System.Windows.Controls.Image img)
            {
                img.MaxWidth = maxWidth;
                img.Stretch = System.Windows.Media.Stretch.Uniform;
                img.StretchDirection = System.Windows.Controls.StretchDirection.DownOnly;
            }
            // 遍历 Paragraph 中的 InlineUIContainer（行内图片）
            else if (block is Paragraph para)
            {
                foreach (var inline in para.Inlines)
                {
                    if (inline is InlineUIContainer iuc 
                        && iuc.Child is System.Windows.Controls.Image inlineImg)
                    {
                        inlineImg.MaxWidth = maxWidth;
                        inlineImg.Stretch = System.Windows.Media.Stretch.Uniform;
                        inlineImg.StretchDirection = System.Windows.Controls.StretchDirection.DownOnly;
                    }
                }
            }
        }
    }

    private async void OnContentChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateImageNameFromContent(); // 实时解析图片引用
        await _dataService.UpdateNoteAsync(_note);
    }

    /// <summary>
    /// 将旧版 ImageName 数据转换为 Markdown 格式插入内容
    /// </summary>
    private void UpgradeLegacyImage()
    {
        if (!string.IsNullOrEmpty(_note.ImageName) && !_note.Content.Contains("!["))
        {
            string imgName = _note.ImageName;
            if (imgName.StartsWith("../images/")) imgName = imgName.Substring("../images/".Length);
            else if (imgName.Contains("/") || imgName.Contains("\\")) imgName = Path.GetFileName(imgName);
            
            // 追加 Markdown 图片链接
            // 直接修改 NoteContent 属性以触发更新
            NoteContent = (_note.Content + $"\n\n![image](../images/{imgName})").TrimStart();
        }
    }

    /// <summary>
    /// 解析内容中的第一个图片链接并更新 ImageName
    /// </summary>
    private void UpdateImageNameFromContent()
    {
        // 匹配 ![alt](path)
        var match = Regex.Match(_note.Content, @"!\[.*?\]\((.*?)\)");
        string? newImageName = null;

        if (match.Success)
        {
             string path = match.Groups[1].Value;
             // 提取文件名 (假设所有图片都在 images 文件夹)
             string fileName = Path.GetFileName(path); 
             if (!string.IsNullOrEmpty(fileName))
             {
                 newImageName = fileName;
             }
        }
        
        // 如果 ImageName 发生变化 (新增、删除或更改图片)
        if (_note.ImageName != newImageName)
        {
            _note.ImageName = newImageName ?? string.Empty; 
        }
    }

    // --- 模式切换 ---

    private void OnToggleModeClick(object sender, RoutedEventArgs e)
    {
        IsEditing = !IsEditing;
        if (IsEditing)
        {
            // Fix Empty Line Issue: Trim leading whitespace when entering edit mode
            // Use NoteContent directly to avoid View binding timing issues
            if (!string.IsNullOrEmpty(NoteContent))
            {
                string trimmed = NoteContent.TrimStart();
                if (NoteContent != trimmed)
                {
                    NoteContent = trimmed;
                }
            }

            Dispatcher.BeginInvoke(new Action(() => 
            {
                NoteEditor.Focus();
                NoteEditor.Select(NoteEditor.Text?.Length ?? 0, 0);
            }));
        }
        else
        {
            // 切换到阅读模式时，延迟约束图片大小（等待文档渲染完成）
            Dispatcher.BeginInvoke(new Action(ConstrainImageSizes), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void UpdateToggleButton()
    {
        if (ModeToggleBtn != null)
        {
            ModeToggleBtn.Content = _isEditing ? "☷" : "✎";
            ModeToggleBtn.ToolTip = _isEditing ? "切换到阅读模式" : "切换到编辑模式";
        }
    }

    // --- 图片路径处理 ---



    // --- 图片粘贴 ---

    private void OnEditorPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (System.Windows.Clipboard.ContainsImage())
            {
                e.Handled = true;
                string fileName = ImageService.SaveImageFromClipboard();
                if (!string.IsNullOrEmpty(fileName))
                {
                    InsertTextAtCaret($"![image](../images/{fileName})");
                }
            }
        }
    }

    private void OnInsertImageFromMenu(object sender, RoutedEventArgs e)
    {
        if (System.Windows.Clipboard.ContainsImage())
        {
            string fileName = ImageService.SaveImageFromClipboard();
            if (!string.IsNullOrEmpty(fileName))
            {
                InsertTextAtCaret($"![image](../images/{fileName})");
            }
        }
    }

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
        int lineStart = text.LastIndexOf('\n', Math.Max(0, caretIndex - 1)) + 1;
        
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
            this.Close();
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

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        var fadeAnim = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150));
        fadeAnim.Completed += (s, _) => this.Close();
        
        var scaleAnim = new DoubleAnimation(1.0, 0.8, TimeSpan.FromMilliseconds(150));
        
        this.BeginAnimation(Window.OpacityProperty, fadeAnim);
        WindowScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, scaleAnim);
        WindowScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, scaleAnim);
    }

    private void PlayPopAnimation()
    {
        var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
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
