using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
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
    private sealed class LibraryListItem
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public bool IsCurrent { get; init; }
        public bool CanDelete { get; init; }
    }

    private readonly Action _onClose;

    private System.Windows.Point _dragStartPoint;
    private bool _isPotentialDrag;
    private bool _canTearOff;
    private bool _isSwipeDragActive;
    private bool _isSwipeMouseCaptured;
    private NoteModel? _draggedItem;
    private ListBoxItem? _draggedListBoxItem;
    private StickyNoteWindow? _currentDraggingWindow;

    private LibraryManager? _libraryManager;
    private ConfigService? _configService;
    private AuthService? _authService;
    private SyncService? _syncService;

    private const double SwipeArchiveThreshold = 95;
    private const double TearOffRegionWidth = 45;

    public ManagerWindow(object viewModel, Action onClose)
    {
        InitializeComponent();
        DataContext = viewModel;
        _onClose = onClose;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = true;
        Dispatcher.InvokeAsync(() => { if (IsVisible) Hide(); });
    }

    public void SetLibraryManager(
        LibraryManager libraryManager,
        ConfigService configService,
        AuthService authService,
        SyncService syncService)
    {
        _libraryManager = libraryManager;
        _configService = configService;
        _authService = authService;
        _syncService = syncService;
        RefreshLibrariesList();
        UpdateThemeToggleButton();
    }

    internal void RefreshLibrariesList()
    {
        if (_configService == null || _libraryManager == null) return;

        var currentLibrary = _libraryManager.CurrentLibrary;
        var currentId = currentLibrary?.Id ?? string.Empty;
        var canDelete = _configService.Libraries.Count > 1;

        var items = new List<LibraryListItem>();
        foreach (var library in _configService.Libraries)
        {
            items.Add(new LibraryListItem
            {
                Id = library.Id,
                Name = library.Name,
                IsCurrent = library.Id == currentId,
                CanDelete = canDelete && library.Id != currentId
            });
        }

        LibrariesList.ItemsSource = items;
        if (currentLibrary != null)
        {
            CurrentLibraryName.Text = currentLibrary.Name;
        }
    }

    private void OnManagerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (SearchBox.Text.Length > 0) SearchBox.Clear();
            else HideWindow();
            e.Handled = true;
        }
    }

    private void OnPickerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm && CategoryPicker.SelectedItem is string item && item != vm.CurrentCategory)
            vm.SelectCategory(item);
    }

    private void OnLibraryButtonClick(object sender, RoutedEventArgs e)
    {
        LibraryPopup.IsOpen = !LibraryPopup.IsOpen;
    }

    private async void OnSwitchLibraryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string libraryId) return;

        try
        {
            if (!await ((App)Application.Current).PrepareSwitchAsync()) return;
            _libraryManager?.SwitchLibrary(libraryId);
            RefreshLibrariesList();
            LibraryPopup.IsOpen = false;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"切换笔记库失败，{LibraryManager.ExplainFailure(ex)}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnDeleteLibraryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string libraryId) return;

        var result = MessageBox.Show(
            "确认删除该笔记库配置吗？\n仅从列表移除，不会删除磁盘数据。",
            "删除笔记库",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            _libraryManager?.RemoveLibrary(libraryId);
            RefreshLibrariesList();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除笔记库失败，{LibraryManager.ExplainFailure(ex)}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnNewLibraryClick(object sender, RoutedEventArgs e)
    {
        LibraryPopup.IsOpen = false;
        if (_libraryManager == null) return;

        if (!await ((App)Application.Current).PrepareSwitchAsync()) return;
        var dialog = new NewLibraryDialog(_libraryManager) { Owner = this };
        if (dialog.ShowDialog() != true || !dialog.Success) return;

        RefreshLibrariesList();
        var newLibrary = _configService?.Libraries.FirstOrDefault(l => l.Name == dialog.LibraryName);
        if (newLibrary == null) return;

        try
        {
            _libraryManager.SwitchLibrary(newLibrary.Id);
            RefreshLibrariesList();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"切换到新笔记库失败，{LibraryManager.ExplainFailure(ex)}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        LibraryPopup.IsOpen = false;
        if (DataContext == null) return;

        if (_configService == null || _authService == null || _syncService == null) return;

        var settings = new SettingsWindow(DataContext, _configService, _authService, _syncService)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        settings.ShowDialog();
        RefreshLibrariesList();
        ((App)Application.Current).ApplyPreferences();
    }

    private void OnCreateQuickNoteClick(object sender, RoutedEventArgs e)
    {
        var dataService = _libraryManager?.GetDataService() ?? new DataService();
        var note = new NoteModel
        {
            Content = string.Empty,
            CreatedAt = DateTime.Now,
            Category = "全部"
        };

        OpenQuickEditor(note, dataService, isNew: true);
    }

    private void OnNoteContentMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (sender is not FrameworkElement element || element.DataContext is not NoteModel note) return;

        var dataService = _libraryManager?.GetDataService() ?? new DataService();
        if (note.IsDeleted)
        {
            if (DataContext is MainViewModel vm && MessageBox.Show("恢复这条笔记？", "回收站", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                vm.RestoreCommand.Execute(note);
        }
        else OpenQuickEditor(note.Copy(), dataService, isNew: false);
        e.Handled = true;
    }

    private void OnDateFilterClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not NoteModel note) return;
        if (DataContext is not MainViewModel vm) return;

        vm.FilterByDateCommand.Execute(note.TargetDate);
        e.Handled = true;
    }

    private void OnOpenLinkedFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not NoteModel note) return;
        if (DataContext is not MainViewModel vm) return;

        vm.OpenFolderPathCommand.Execute(note);
        e.Handled = true;
    }

    private void OpenQuickEditor(NoteModel note, IDataService dataService, bool isNew)
    {
        const double editorWidth = 320;
        const double editorHeight = 220;
        var managerWidth = ActualWidth > 0 ? ActualWidth : Width;
        var managerHeight = ActualHeight > 0 ? ActualHeight : Height;

        if (isNew) note.LibraryPath = dataService.LibraryPath;
        var editor = new SimpleNoteEditorWindow(note, dataService, isNew, () => ReloadNotesAsync(isNew))
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = Left + Math.Max(0, (managerWidth - editorWidth) / 2),
            Top = Top + Math.Max(0, (managerHeight - editorHeight) / 2)
        };

        editor.ShowDialog();
    }

    private async System.Threading.Tasks.Task ReloadNotesAsync(bool fromQuickCreate = false)
    {
        if (DataContext is MainViewModel vm)
        {
            await vm.RefreshAfterQuickEditAsync(fromQuickCreate);
        }
    }

    public async void ShowAt(DockWindow dock)
    {
        if (DataContext is MainViewModel vm)
        {
            await vm.RefreshAfterQuickEditAsync(fromQuickCreate: false);
        }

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
                targetLeft = dock.Left - Width - 10;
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
                targetTop = dock.Top - Height - 10;
                startOffsetY = 50;
                break;
        }

        var dpi = VisualTreeHelper.GetDpi(dock);
        var work = currentScreen.WorkingArea;
        Left = Math.Clamp(targetLeft, work.Left / dpi.DpiScaleX,
            Math.Max(work.Left / dpi.DpiScaleX, work.Right / dpi.DpiScaleX - Width));
        Top = Math.Clamp(targetTop, work.Top / dpi.DpiScaleY,
            Math.Max(work.Top / dpi.DpiScaleY, work.Bottom / dpi.DpiScaleY - Height));

        Show();
        Activate();

        Opacity = 0;
        CardTranslate.X = startOffsetX;
        CardTranslate.Y = startOffsetY;

        var duration = TimeSpan.FromMilliseconds(300);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var moveXAnim = new DoubleAnimation(startOffsetX, 0, duration) { EasingFunction = ease };
        var moveYAnim = new DoubleAnimation(startOffsetY, 0, duration) { EasingFunction = ease };
        var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));

        CardTranslate.BeginAnimation(TranslateTransform.XProperty, moveXAnim);
        CardTranslate.BeginAnimation(TranslateTransform.YProperty, moveYAnim);
        BeginAnimation(Window.OpacityProperty, fadeAnim);
    }

    public void HideWindow()
    {
        var duration = TimeSpan.FromMilliseconds(200);
        var fadeAnim = new DoubleAnimation(1, 0, duration);
        fadeAnim.Completed += (_, _) => Hide();
        BeginAnimation(Window.OpacityProperty, fadeAnim);
    }

    private void OnHeaderDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        _onClose.Invoke();
        HideWindow();
    }

    private void OnSortModeClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.ChangeSortModeCommand.Execute(null);
            SortModeIcon.Text = vm.SortModeText;
        }
    }

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        if (_configService == null) return;

        var currentTheme = string.IsNullOrWhiteSpace(_configService.ThemeId)
            ? "default"
            : _configService.ThemeId.Trim().ToLowerInvariant();
        var nextTheme = currentTheme == "default" ? "classic-gray" : "default";

        _configService.ThemeId = nextTheme;
        try { _configService.SaveConfig(); }
        catch
        {
            _configService.ThemeId = currentTheme;
            MessageBox.Show("无法保存主题，请检查本地配置目录权限。");
            return;
        }

        if (Application.Current is App app)
        {
            app.ApplyTheme(nextTheme);
        }

        UpdateThemeToggleButton();
    }

    private void UpdateThemeToggleButton()
    {
        if (_configService == null) return;

        var currentTheme = string.IsNullOrWhiteSpace(_configService.ThemeId)
            ? "default"
            : _configService.ThemeId.Trim().ToLowerInvariant();

        ThemeButton.Content = currentTheme == "default" ? "BW" : "DF";
        ThemeButton.ToolTip = currentTheme == "default" ? "切换为灰阶主题" : "切换为默认主题";
    }

    private void ListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInsideInteractiveControl(source))
        {
            return;
        }

        _dragStartPoint = e.GetPosition(this);

        var item = GetElementFromPoint(NotesListBox, e.GetPosition(NotesListBox)) as ListBoxItem;
        if (item == null) return;

        if (item.Content is not NoteModel { IsDeleted: false } note) return;
        _draggedItem = note;
        _draggedListBoxItem = item;
        _isPotentialDrag = true;
        _isSwipeDragActive = false;
        _currentDraggingWindow = null;

        var transform = GetOrCreateTranslateTransform(item);
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        item.BeginAnimation(UIElement.OpacityProperty, null);
        transform.X = 0;
        item.Opacity = 1;

        System.Windows.Point posInItem = e.GetPosition(item);
        _canTearOff = posInItem.X <= TearOffRegionWidth;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    private void OnResizeGripDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        e.Handled = true;
        ReleaseCapture();
        SendMessage(new System.Windows.Interop.WindowInteropHelper(this).Handle, 0x112, (IntPtr)0xF006, IntPtr.Zero);
    }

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
            ResetDragState(resetSwipeVisual: true);
            return;
        }

        var currentPoint = e.GetPosition(this);
        bool isOutside = currentPoint.X < 0 || currentPoint.X > ActualWidth || currentPoint.Y < 0 || currentPoint.Y > ActualHeight;

        if (isOutside && _canTearOff)
        {
            _isPotentialDrag = false;
            var dataService = _libraryManager?.GetDataService() ?? new DataService();
            _currentDraggingWindow = new StickyNoteWindow(_draggedItem.Copy(), dataService, () => _ = ReloadNotesAsync());

            var screenPos = PointToScreen(currentPoint);
            _currentDraggingWindow.Left = screenPos.X - 110;
            _currentDraggingWindow.Top = screenPos.Y - 20;
            _currentDraggingWindow.Show();
            return;
        }

        if (_canTearOff || _draggedListBoxItem == null || _draggedItem.IsDone) return;

        var deltaX = currentPoint.X - _dragStartPoint.X;
        var deltaY = Math.Abs(currentPoint.Y - _dragStartPoint.Y);
        if (deltaY > 40) return;

        if (deltaX <= 0)
        {
            var resetTransform = GetOrCreateTranslateTransform(_draggedListBoxItem);
            resetTransform.X = 0;
            _draggedListBoxItem.Opacity = 1;
            return;
        }

        if (!_isSwipeDragActive && deltaX < 8) return;
        if (!_isSwipeDragActive)
        {
            _isSwipeDragActive = true;
            if (!_isSwipeMouseCaptured)
            {
                _isSwipeMouseCaptured = NotesListBox.CaptureMouse();
            }
        }

        var transform = GetOrCreateTranslateTransform(_draggedListBoxItem);
        transform.X = Math.Max(0, Math.Min(deltaX, 220));
        _draggedListBoxItem.Opacity = 1 - Math.Min(transform.X / 260, 0.5);
    }

    private void ListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggedItem != null && _draggedListBoxItem != null && !_canTearOff && _isSwipeDragActive)
        {
            var item = _draggedListBoxItem;
            var note = _draggedItem;
            var transform = GetOrCreateTranslateTransform(item);

            if (transform.X > SwipeArchiveThreshold && !note.IsDone && DataContext is MainViewModel vm)
            {
                var outAnim = new DoubleAnimation(transform.X, 260, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var fadeAnim = new DoubleAnimation(item.Opacity, 0.2, TimeSpan.FromMilliseconds(140));
                outAnim.Completed += (_, _) =>
                {
                    vm.MarkAsDoneCommand.Execute(note);
                    var backAnim = new DoubleAnimation(260, 0, TimeSpan.FromMilliseconds(120));
                    transform.BeginAnimation(TranslateTransform.XProperty, backAnim);
                    item.Opacity = 1;
                };

                transform.BeginAnimation(TranslateTransform.XProperty, outAnim);
                item.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
            }
            else
            {
                var backAnim = new DoubleAnimation(transform.X, 0, TimeSpan.FromMilliseconds(120))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                transform.BeginAnimation(TranslateTransform.XProperty, backAnim);
                item.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(item.Opacity, 1, TimeSpan.FromMilliseconds(120)));
            }
        }

        ResetDragState(resetSwipeVisual: false);
    }

    private void ResetDragState(bool resetSwipeVisual)
    {
        if (resetSwipeVisual && _draggedListBoxItem != null)
        {
            var transform = GetOrCreateTranslateTransform(_draggedListBoxItem);
            transform.BeginAnimation(TranslateTransform.XProperty, null);
            _draggedListBoxItem.BeginAnimation(UIElement.OpacityProperty, null);
            transform.X = 0;
            _draggedListBoxItem.Opacity = 1;
        }

        _isPotentialDrag = false;
        _isSwipeDragActive = false;
        _draggedItem = null;
        _draggedListBoxItem = null;
        _currentDraggingWindow = null;

        if (_isSwipeMouseCaptured)
        {
            NotesListBox.ReleaseMouseCapture();
            _isSwipeMouseCaptured = false;
        }
    }

    private static bool IsInsideInteractiveControl(DependencyObject source)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (current is Button || current is TextBox || current is PasswordBox ||
                current is ComboBox || current is DatePicker || current is Slider ||
                current is System.Windows.Controls.Primitives.ScrollBar || current is MenuItem)
            {
                return true;
            }

            if (current is ListBoxItem)
            {
                break;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static TranslateTransform GetOrCreateTranslateTransform(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform translate)
        {
            return translate;
        }

        translate = new TranslateTransform();
        element.RenderTransform = translate;
        return translate;
    }

    private object? GetElementFromPoint(System.Windows.Controls.ListBox listbox, System.Windows.Point point)
    {
        var element = listbox.InputHitTest(point) as UIElement;
        while (element != null)
        {
            if (element == listbox) return null;
            if (element is ListBoxItem item) return item;
            element = VisualTreeHelper.GetParent(element) as UIElement;
        }

        return null;
    }
}
