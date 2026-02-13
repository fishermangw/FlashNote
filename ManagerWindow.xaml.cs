using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FlashNote.Models;
using FlashNote.Services;
using FlashNote.ViewModels;

namespace FlashNote;

public partial class ManagerWindow : Window
{
    private Action _onClose;
    private bool _isDarkTheme = false; 
    
    private System.Windows.Point _dragStartPoint;
    private bool _isPotentialDrag = false;
    private bool _canTearOff = false;
    private bool _isSwipeActionTriggered = false; 
    private NoteModel? _draggedItem;
    private StickyNoteWindow? _currentDraggingWindow = null;
    
    // 笔记库管理
    private LibraryManager? _libraryManager;
    private ConfigService? _configService;

    public ManagerWindow(object viewModel, Action onClose)
    {
        InitializeComponent();
        this.DataContext = viewModel;
        _onClose = onClose;
    }
    
    // 设置LibraryManager（由App.xaml.cs调用）
    public void SetLibraryManager(LibraryManager libraryManager, ConfigService configService)
    {
        _libraryManager = libraryManager;
        _configService = configService;
        RefreshLibrariesList();
    }
    
    // 刷新笔记库列表
    private void RefreshLibrariesList()
    {
        if (_configService == null) return;
        
        LibrariesList.ItemsSource = _configService.Libraries;
        
        // 更新当前笔记库名称
        var currentLibrary = _libraryManager?.CurrentLibrary;
        if (currentLibrary != null)
        {
            CurrentLibraryName.Text = currentLibrary.Name;
        }
    }
    
    // 点击笔记库按钮，显示/隐藏Popup
    private void OnLibraryButtonClick(object sender, RoutedEventArgs e)
    {
        LibraryPopup.IsOpen = !LibraryPopup.IsOpen;
    }
    
    // 切换笔记库
    private void OnSwitchLibraryClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.Tag is string libraryId)
        {
            try
            {
                _libraryManager?.SwitchLibrary(libraryId);
                RefreshLibrariesList();
                LibraryPopup.IsOpen = false;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"切换笔记库失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
    
    // 新建笔记库
    private void OnNewLibraryClick(object sender, RoutedEventArgs e)
    {
        LibraryPopup.IsOpen = false;
        
        if (_libraryManager == null) return;
        
        var dialog = new NewLibraryDialog(_libraryManager) { Owner = this };
        
        if (dialog.ShowDialog() == true && dialog.Success)
        {
            RefreshLibrariesList();
            var newLibrary = _configService?.Libraries.FirstOrDefault(l => l.Name == dialog.LibraryName);
            if (newLibrary != null)
            {
                try
                {
                    _libraryManager.SwitchLibrary(newLibrary.Id);
                    RefreshLibrariesList();
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show($"切换到新笔记库失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }

    public void ShowAt(DockWindow dock)
    {
        var currentScreen = WpfScreenHelper.Screen.GetScreenFrom(dock);
        double targetLeft = 0;
        double targetTop = 0;
        double startOffsetX = 0;
        double startOffsetY = 0;

        switch (dock.CurrentDockSide)
        {
            case DockSide.Left:
                targetLeft = dock.Left + dock.ActualWidth + 10;
                targetTop = dock.Top;
                startOffsetX = -50;
                break;
            case DockSide.Right:
                targetLeft = dock.Left - this.Width - 10;
                targetTop = dock.Top;
                startOffsetX = 50;
                break;
            case DockSide.Top:
                targetLeft = dock.Left;
                targetTop = dock.Top + dock.ActualHeight + 10;
                startOffsetY = -50;
                break;
            case DockSide.Bottom:
                targetLeft = dock.Left;
                targetTop = dock.Top - this.Height - 10;
                startOffsetY = 50;
                break;
        }

        this.Left = targetLeft;
        this.Top = targetTop;
        
        this.Show();
        this.Activate();

        this.Opacity = 0;
        CardTranslate.X = startOffsetX;
        CardTranslate.Y = startOffsetY;

        var duration = TimeSpan.FromMilliseconds(300);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var moveXAnim = new DoubleAnimation(startOffsetX, 0, duration) { EasingFunction = ease };
        var moveYAnim = new DoubleAnimation(startOffsetY, 0, duration) { EasingFunction = ease };
        var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));

        CardTranslate.BeginAnimation(TranslateTransform.XProperty, moveXAnim);
        CardTranslate.BeginAnimation(TranslateTransform.YProperty, moveYAnim);
        this.BeginAnimation(Window.OpacityProperty, fadeAnim);
    }

    public void HideWindow()
    {
        var duration = TimeSpan.FromMilliseconds(200);
        var fadeAnim = new DoubleAnimation(1, 0, duration);
        fadeAnim.Completed += (s, e) => this.Hide();
        this.BeginAnimation(Window.OpacityProperty, fadeAnim);
    }

    private void OnHeaderDown(object sender, System.Windows.Input.MouseButtonEventArgs e) 
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { this.DragMove(); } catch { }
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        _onClose?.Invoke();
        HideWindow();
    }

    private void OnSortModeClick(object sender, RoutedEventArgs e)
    {
        if (this.DataContext is MainViewModel vm)
        {
            vm.ChangeSortModeCommand.Execute(null);
            // 更新按钮图标
            SortModeIcon.Text = vm.SortModeText;
        }
    }

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        _isDarkTheme = !_isDarkTheme;
        UpdateThemeResources(_isDarkTheme);
        ThemeButton.Content = _isDarkTheme ? "☀" : "🌙"; 
    }

    private void UpdateThemeResources(bool isDark)
    {
        var dict = System.Windows.Application.Current.Resources;

        if (isDark)
        {
            // === Dark Mode ===
            dict["WindowBackground"] = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#252526"));
            dict["HeaderBackground"] = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2D2D30"));
            
            // 【优化】深色模式卡片背景稍微带点透明度 (F2 = ~95% opacity) 避免死黑
            dict["CardBackground"]   = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F2252526"));
            
            dict["PrimaryText"]      = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EEEEEE"));
            dict["SecondaryText"]    = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#AAAAAA"));
            
            dict["DateTodayColor"]    = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FFFFFF")); 
            dict["DateTomorrowColor"] = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#888888")); 
            dict["DateFutureColor"]   = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#555555")); 

            dict["IconColor"]        = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#CCCCCC"));
            dict["IconHoverColor"]   = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FFFFFF"));
            dict["BorderBrush"]      = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3F3F46"));
            dict["SeparatorBrush"]   = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#333333"));
            dict["HoverBackground"]  = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#37373D"));
            dict["DecorateBar"]      = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#555555"));
            dict["ShadowColor"]      = System.Windows.Media.Colors.Black; 
        }
        else
        {
            // === Light Mode ===
            dict["WindowBackground"] = new SolidColorBrush(System.Windows.Media.Colors.White);
            dict["HeaderBackground"] = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F9F9F9"));
            dict["CardBackground"]   = new SolidColorBrush(System.Windows.Media.Colors.White);
            dict["PrimaryText"]      = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#333333"));
            dict["SecondaryText"]    = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#999999"));
            
            dict["DateTodayColor"]    = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#666666")); 
            dict["DateTomorrowColor"] = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#999999")); 
            dict["DateFutureColor"]   = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#BBBBBB")); 

            dict["IconColor"]        = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#AAAAAA"));
            dict["IconHoverColor"]   = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#666666"));
            dict["BorderBrush"]      = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EEEEEE"));
            dict["SeparatorBrush"]   = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F0F0F0"));
            dict["HoverBackground"]  = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F5F7FA"));
            dict["DecorateBar"]      = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#E0E0E0"));
            dict["ShadowColor"]      = System.Windows.Media.Colors.Black;
        }
    }

    private void ListBox_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
        
        var item = GetElementFromPoint(NotesListBox, e.GetPosition(NotesListBox)) as System.Windows.Controls.ListBoxItem;
        if (item != null)
        {
            _draggedItem = item.Content as NoteModel;
            _isPotentialDrag = true;
            _isSwipeActionTriggered = false; 
            _currentDraggingWindow = null; 

            System.Windows.Point posInItem = e.GetPosition(item);
            
            // Increase tear-off area to 150 (from 60)
            if (posInItem.X < 150) _canTearOff = true;
            else _canTearOff = false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    private void OnResizeGripDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            e.Handled = true;
            ReleaseCapture();
            SendMessage(new System.Windows.Interop.WindowInteropHelper(this).Handle, 0x112, (IntPtr)0xF006, IntPtr.Zero);
        }
    }
    
    // ...


    private void ListBox_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_currentDraggingWindow != null)
        {
            var screenPos = PointToScreen(e.GetPosition(this));
            _currentDraggingWindow.Left = screenPos.X - 110; 
            _currentDraggingWindow.Top = screenPos.Y - 20; 
            return;
        }

        if (!_isPotentialDrag || _draggedItem == null) return;
        
        if (e.LeftButton == MouseButtonState.Released)
        {
            _isPotentialDrag = false;
            _draggedItem = null;
            return;
        }

        var currentPoint = e.GetPosition(this);
        bool isOutside = currentPoint.X < 0 || currentPoint.X > this.ActualWidth ||
                         currentPoint.Y < 0 || currentPoint.Y > this.ActualHeight;

        if (isOutside && _canTearOff)
        {
            _isPotentialDrag = false; 
            var dataService = _libraryManager?.GetDataService() ?? new DataService();
            _currentDraggingWindow = new StickyNoteWindow(_draggedItem, dataService, async () => 
            {
                if (this.DataContext is MainViewModel vm)
                {
                    await vm.LoadNotesAsync(vm.SearchText, vm.CurrentCategory);
                }
            });
            var screenPos = PointToScreen(currentPoint);
            _currentDraggingWindow.Left = screenPos.X - 110;
            _currentDraggingWindow.Top = screenPos.Y - 20;
            _currentDraggingWindow.Show();
            return;
        }

        if (!_canTearOff && !_isSwipeActionTriggered && _draggedItem != null)
        {
            double deltaX = currentPoint.X - _dragStartPoint.X;
            double deltaY = Math.Abs(currentPoint.Y - _dragStartPoint.Y);

            if (deltaY < 30)
            {
                if (deltaX > 80 && !_draggedItem.IsDone)
                {
                    if (this.DataContext is MainViewModel vm)
                    {
                        vm.MarkAsDoneCommand.Execute(_draggedItem);
                        _isSwipeActionTriggered = true; 
                    }
                }
                else if (deltaX < -80 && _draggedItem.IsDone)
                {
                    if (this.DataContext is MainViewModel vm)
                    {
                        vm.MarkAsUndoneCommand.Execute(_draggedItem);
                        _isSwipeActionTriggered = true;
                    }
                }
            }
        }
    }

    private void ListBox_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _isPotentialDrag = false;
        _draggedItem = null;
        _currentDraggingWindow = null;
    }

    private object? GetElementFromPoint(System.Windows.Controls.ListBox listbox, System.Windows.Point point)
    {
        UIElement? element = listbox.InputHitTest(point) as UIElement;
        while (element != null)
        {
            if (element == listbox) return null;
            if (element is System.Windows.Controls.ListBoxItem item) return item;
            element = VisualTreeHelper.GetParent(element) as UIElement;
        }
        return null;
    }
}
