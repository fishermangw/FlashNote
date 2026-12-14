using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using FlashNote.Services;
using FlashNote.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FlashNote;

public partial class App : System.Windows.Application
{
    private DockWindow? _dockWindow;
    private MainWindow? _mainWindow;
    private ManagerWindow? _managerWindow;
    private MainViewModel? _viewModel;
    private GlobalHotkeyService? _hotkeyService;

    private ConfigService? _configService;
    private LibraryManager? _libraryManager;
    private DataMigrationService? _migrationService;
    private SyncService? _syncService;
    private IDataService? _observedDataService;
    private DispatcherTimer? _dockStatusTimer;
    private DispatcherTimer? _autoSyncDebounceTimer;
    private Task _autoSync = Task.CompletedTask;
    private Task _dailyBackup = Task.CompletedTask;
    private bool _closing;
    private bool _notesHidden;
    private DateTime _day;
    private Mutex? _instance;

    public IServiceProvider ServiceProvider { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _instance = new Mutex(false, @"Local\FlashNote.Desktop");
        try
        {
            if (!_instance.WaitOne(0))
            {
                _instance.Dispose();
                _instance = null;
                MessageBox.Show("FlashNote 已在运行，请使用悬浮球或快捷键。");
                Shutdown();
                return;
            }
        }
        catch (AbandonedMutexException) { /* 上次进程意外退出，当前进程已取得互斥锁。 */ }
        var serviceCollection = new ServiceCollection();
        ConfigureServices(serviceCollection);
        ServiceProvider = serviceCollection.BuildServiceProvider();

        InitializeApplication();
    }

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ConfigService>();
        services.AddSingleton<IDataService, DataService>();
        services.AddSingleton<LibraryManager>();
        services.AddSingleton<DataMigrationService>();
        services.AddSingleton<AuthService>();
        services.AddSingleton<SyncService>();
        services.AddSingleton<GlobalHotkeyService>();
        services.AddSingleton<ITagService, TagService>();

        services.AddTransient<MainViewModel>();
        services.AddTransient<MainWindow>();

    }

    private async void InitializeApplication()
    {
        try
        {
            _configService = ServiceProvider.GetRequiredService<ConfigService>();
            _configService.LoadConfig();
            ApplyLanguage(_configService.Language);
            ApplyTheme(_configService.ThemeId);
            _libraryManager = ServiceProvider.GetRequiredService<LibraryManager>();
            _libraryManager.Initialize();
            _migrationService = ServiceProvider.GetRequiredService<DataMigrationService>();
            _syncService = ServiceProvider.GetRequiredService<SyncService>();
            _syncService.LocalFilesChanged += OnSynced;
            _observedDataService = _libraryManager.GetDataService();
            _observedDataService.NotesChanged += OnDataServiceNotesChanged;
            _libraryManager.LibrarySwitched += OnLibrarySwitched;
            await MigrateCurrentAsync();

            _viewModel = ServiceProvider.GetRequiredService<MainViewModel>();
            _dockWindow = new DockWindow();
            _dockWindow.OpenManagerRequested += ShowManagerWindow;
            _dockWindow.OpenInputRequested += ToggleMainWindow;
            _dockWindow.ToggleNotesRequested += ToggleNotes;
            _dockWindow.ExitRequested += ExitSafely;
            _mainWindow = new MainWindow { DataContext = _viewModel };
            _managerWindow = new ManagerWindow(_viewModel, HideManagerWindow);
            _managerWindow.SetLibraryManager(_libraryManager, _configService,
                ServiceProvider.GetRequiredService<AuthService>(), _syncService);
            _managerWindow.Deactivated += OnManagerDeactivated;
            _hotkeyService = ServiceProvider.GetRequiredService<GlobalHotkeyService>();
            _dockWindow.Show();
            if (!TrySetHotkey(_configService.Hotkey))
                MessageBox.Show("快捷键已被占用或格式无效。请右键悬浮球快速输入，在设置中修改快捷键。");
            _dockStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _dockStatusTimer.Tick += (_, _) => CheckDayAndReminders();
            _dockStatusTimer.Start();
            _day = DateTime.Today;
            ApplyPreferences();
        }
        catch
        {
            MessageBox.Show("初始化失败。请检查配置和笔记库是否可读写、所在磁盘是否已连接。原始文件将保留。", "FlashNote", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal bool TrySetHotkey(string shortcut) =>
        _dockWindow != null && _hotkeyService?.Register(_dockWindow, ToggleMainWindow, shortcut) == true;

    private async Task MigrateCurrentAsync()
    {
        if (_libraryManager?.CurrentLibrary is not { } library || _migrationService == null) return;
        try { await WithFilesAsync(() => _migrationService.MigrateLibrary(library.Path)); }
        catch { MessageBox.Show("迁移未完成，请检查笔记库和迁移备份后重试。", "FlashNote"); }
    }

    private static async Task WithFilesAsync(Action action)
    {
        await LibraryIO.Gate.WaitAsync();
        try { await Task.Run(action); }
        finally { LibraryIO.Gate.Release(); }
    }

    public void ApplyLanguage(string? language)
    {
        var code = string.IsNullOrWhiteSpace(language) ? "zh-CN" : language.Trim();

        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            Thread.CurrentThread.CurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
        }
        catch (CultureNotFoundException)
        {
            var fallback = CultureInfo.GetCultureInfo("zh-CN");
            Thread.CurrentThread.CurrentCulture = fallback;
            Thread.CurrentThread.CurrentUICulture = fallback;
            CultureInfo.DefaultThreadCurrentCulture = fallback;
            CultureInfo.DefaultThreadCurrentUICulture = fallback;
        }
    }

    public void ApplyTheme(string? themeId)
    {
        var normalized = string.IsNullOrWhiteSpace(themeId) ? "default" : themeId.Trim().ToLowerInvariant();
        var dict = Current.Resources;

        switch (normalized)
        {
            case "classic-gray":
                ApplyPalette(dict,
                    windowBg: "#F1F2F4",
                    headerBg: "#E5E7EB",
                    cardBg: "#FBFBFC",
                    primaryText: "#1F2937",
                    secondaryText: "#6B7280",
                    dateToday: "#4B5563",
                    dateTomorrow: "#6B7280",
                    dateFuture: "#9CA3AF",
                    icon: "#6B7280",
                    iconHover: "#374151",
                    border: "#D1D5DB",
                    separator: "#E5E7EB",
                    hoverBg: "#EDEFF2",
                    decorate: "#C9CDD3",
                    selectedBorder: "#22C55E",
                    dimmer: "#000000",
                    shadow: "#5A6472");
                break;

            case "high-contrast":
                ApplyPalette(dict,
                    windowBg: "#151515",
                    headerBg: "#202020",
                    cardBg: "#1A1A1A",
                    primaryText: "#FAFAFA",
                    secondaryText: "#BDBDBD",
                    dateToday: "#FFFFFF",
                    dateTomorrow: "#E0E0E0",
                    dateFuture: "#9E9E9E",
                    icon: "#D4D4D4",
                    iconHover: "#FFFFFF",
                    border: "#3D3D3D",
                    separator: "#2D2D2D",
                    hoverBg: "#2A2A2A",
                    decorate: "#4A4A4A",
                    selectedBorder: "#4ADE80",
                    dimmer: "#000000",
                    shadow: "#000000");
                break;

            default:
                normalized = "default";
                ApplyPalette(dict,
                    windowBg: "#FFFFFF",
                    headerBg: "#F9F9F9",
                    cardBg: "#FFFFFF",
                    primaryText: "#333333",
                    secondaryText: "#999999",
                    dateToday: "#666666",
                    dateTomorrow: "#999999",
                    dateFuture: "#BBBBBB",
                    icon: "#AAAAAA",
                    iconHover: "#666666",
                    border: "#EEEEEE",
                    separator: "#F0F0F0",
                    hoverBg: "#F5F7FA",
                    decorate: "#E0E0E0",
                    selectedBorder: "#22C55E",
                    dimmer: "#000000",
                    shadow: "#000000");
                break;
        }

        if (_configService != null && !string.Equals(_configService.ThemeId, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _configService.ThemeId = normalized;
            _configService.SaveConfig();
        }
    }

    private static void ApplyPalette(
        ResourceDictionary dict,
        string windowBg,
        string headerBg,
        string cardBg,
        string primaryText,
        string secondaryText,
        string dateToday,
        string dateTomorrow,
        string dateFuture,
        string icon,
        string iconHover,
        string border,
        string separator,
        string hoverBg,
        string decorate,
        string selectedBorder,
        string dimmer,
        string shadow)
    {
        SetBrush(dict, "WindowBackground", windowBg);
        SetBrush(dict, "HeaderBackground", headerBg);
        SetBrush(dict, "CardBackground", cardBg);

        SetBrush(dict, "PrimaryText", primaryText);
        SetBrush(dict, "SecondaryText", secondaryText);

        SetBrush(dict, "DateTodayColor", dateToday);
        SetBrush(dict, "DateTomorrowColor", dateTomorrow);
        SetBrush(dict, "DateFutureColor", dateFuture);

        SetBrush(dict, "IconColor", icon);
        SetBrush(dict, "IconHoverColor", iconHover);
        SetBrush(dict, "BorderBrush", border);
        SetBrush(dict, "SeparatorBrush", separator);
        SetBrush(dict, "HoverBackground", hoverBg);
        SetBrush(dict, "DecorateBar", decorate);
        SetBrush(dict, "SelectedBorder", selectedBorder);
        SetBrush(dict, "DimmerBrush", dimmer);

        dict["ShadowColor"] = (Color)ColorConverter.ConvertFromString(shadow);
    }

    private static void SetBrush(ResourceDictionary dict, string key, string color)
    {
        dict[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }

    private async void OnManagerDeactivated(object? sender, EventArgs e)
    {
        if (_managerWindow == null || !_managerWindow.IsVisible) return;

        await Task.Delay(100);

        var activeWindow = Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        if (activeWindow is StickyNoteWindow or SimpleNoteEditorWindow or SettingsWindow or ReviewWindow or NewLibraryDialog || !_managerWindow.IsEnabled)
        {
            return;
        }

        if (activeWindow == null || !ReferenceEquals(activeWindow, _managerWindow))
        {
            _managerWindow.HideWindow();
        }
    }

    private void ToggleMainWindow()
    {
        if (_mainWindow == null || _closing || _managerWindow?.IsEnabled == false) return;

        if (_mainWindow.IsVisible && _mainWindow.IsActive)
        {
            _mainWindow.HideWindow();
        }
        else
        {
            if (!_mainWindow.IsVisible)
            {
                _mainWindow.Show();
            }

            _mainWindow.Activate();
            _mainWindow.FocusInput();
        }
    }

    private void ShowManagerWindow()
    {
        if (_dockWindow == null || _managerWindow == null || !_managerWindow.IsEnabled || _closing) return;

        if (_managerWindow.IsVisible)
        {
            _managerWindow.HideWindow();
        }
        else
        {
            _managerWindow.ShowAt(_dockWindow);
        }
    }

    private void HideManagerWindow()
    {
        _managerWindow?.HideWindow();
    }

    private void ToggleNotes()
    {
        var windows = Windows.OfType<StickyNoteWindow>().ToArray();
        if (windows.Length == 0) return;
        _notesHidden = windows.Any(w => w.IsVisible);
        if (_notesHidden) _notice?.Close();
        foreach (var window in windows)
            if (_notesHidden) window.Hide(); else window.Show();
        _dockWindow?.SetNotesHidden(_notesHidden);
    }

    internal async Task<bool> PrepareSwitchAsync()
    {
        if (_viewModel == null || _viewModel.IsSubmitting || !_viewModel.FlushDraft())
        {
            MessageBox.Show("笔记或草稿尚未保存，请稍后重试。");
            return false;
        }
        foreach (var editor in Windows.OfType<SimpleNoteEditorWindow>().ToArray())
            if (!await editor.SaveAndCloseAsync()) return false;
        foreach (var note in Windows.OfType<StickyNoteWindow>().ToArray())
            if (!await note.SaveAndCloseAsync()) return false;
        _notesHidden = false;
        _dockWindow?.SetNotesHidden(false);
        return _viewModel.FlushDraft() && !_viewModel.IsSubmitting;
    }

    private async void OnLibrarySwitched(object? sender, EventArgs e)
    {
        if (_viewModel == null) return;
        _notice?.Close();
        _scheduled = [];
        _mainWindow?.Hide();
        _managerWindow?.RefreshLibrariesList();
        // Migrate under the shared write gate before the reload can observe any files.
        var migration = MigrateCurrentAsync();
        var reload = _viewModel.ReloadForLibrarySwitchAsync();
        await Task.WhenAll(migration, reload);
        ApplyPreferences();
    }

    private void OnSynced()
    {
        _observedDataService?.InvalidateCache();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            if (_closing || _viewModel == null) return;
            await _viewModel.RefreshAsync();
            await RefreshDockStatusAsync();
        });
    }

    private void OnDataServiceNotesChanged()
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_closing) return;
            _ = RefreshDockStatusAsync();
            ScheduleAutoSync();
        });
    }

    internal void ApplyPreferences()
    {
        if (_viewModel == null) return;
        _viewModel.RefreshFontSize();
        _ = RefreshDockStatusAsync();
        ScheduleAutoSync();
        if (_configService?.AutoBackup == true && _dailyBackup.IsCompleted)
            _dailyBackup = DailyBackupAsync();
    }

    private async Task DailyBackupAsync()
    {
        foreach (var library in _configService!.Libraries.ToArray())
        {
            try { await WithFilesAsync(() => BackupService.Daily(library.Path)); }
            catch { _viewModel!.Status = "部分笔记库未完成备份，请检查空间与权限。"; }
        }
    }

    private bool CanAutoSync => _configService is { SyncEnabled: true, AutoSync: true } config &&
        config.Libraries.Any(l => l.SyncEnabled) && !_closing;

    private void ScheduleAutoSync()
    {
        _autoSyncDebounceTimer?.Stop();
        if (!CanAutoSync) return;
        if (_autoSyncDebounceTimer == null)
        {
            _autoSyncDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _autoSyncDebounceTimer.Tick += (_, _) =>
            {
                _autoSyncDebounceTimer.Stop();
                if (!CanAutoSync) return;
                if (!_autoSync.IsCompleted) { ScheduleAutoSync(); return; }
                _autoSync = SyncNowAsync();
            };
        }
        _autoSyncDebounceTimer.Start();
        if (_viewModel != null && !_viewModel.CanUndo) _viewModel.Status = "等待同步";
    }

    private async Task SyncNowAsync()
    {
        _viewModel!.Status = "正在同步…";
        try
        {
            var result = await _syncService!.ManualSyncAsync();
            _viewModel.Status = result.Success ? $"已同步 · {DateTime.Now:HH:mm}" : "未同步 · " + result.Message;
        }
        catch { _viewModel.Status = "未同步，请在设置中检查连接并重试。"; }
    }

    private int _dockRequest;
    private async Task RefreshDockStatusAsync()
    {
        if (_dockWindow == null || _observedDataService == null) return;
        int request = ++_dockRequest;
        try
        {
            var schedule = await _observedDataService.GetPendingScheduleAsync(DateTime.Today);
            if (request != _dockRequest || _closing) return;
            _dockWindow.UpdateStatusDistribution(schedule.Overdue, schedule.Today, schedule.Tomorrow, schedule.Other);
            UpdateReminders(schedule.Reminders);
        }
        catch { _viewModel!.Status = "无法刷新待办，请检查库目录。"; }
    }

    private async void ExitSafely()
    {
        if (_closing || Windows.OfType<SettingsWindow>().Any()) return;
        _closing = true;
        try
        {
            if (!await PrepareSwitchAsync()) { _closing = false; return; }
            _autoSyncDebounceTimer?.Stop();
            _mainWindow?.Hide();
            _managerWindow?.Hide();
            _notice?.Close();
            await Task.WhenAll(_dailyBackup, _autoSync);
            Shutdown();
        }
        catch
        {
            _closing = false;
            MessageBox.Show("退出未完成，请检查未保存的笔记、备份和同步状态后重试。", "FlashNote");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _closing = true;
        _dockStatusTimer?.Stop();
        _autoSyncDebounceTimer?.Stop();
        _viewModel?.FlushDraft();
        if (_observedDataService != null) _observedDataService.NotesChanged -= OnDataServiceNotesChanged;
        if (_syncService != null) _syncService.LocalFilesChanged -= OnSynced;
        _hotkeyService?.Unregister();
        _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
