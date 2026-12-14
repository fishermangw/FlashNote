using System;
using System.Diagnostics;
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
    private bool _isAutoSyncRunning;

    public IServiceProvider ServiceProvider { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
        services.AddTransient<ManagerWindow>();
    }

    private void InitializeApplication()
    {
        try
        {
            _configService = ServiceProvider.GetRequiredService<ConfigService>();
            _configService.LoadConfig();

            ApplyLanguage(_configService.Language);
            ApplyTheme(_configService.ThemeId);

            _migrationService = ServiceProvider.GetRequiredService<DataMigrationService>();
            _syncService = ServiceProvider.GetRequiredService<SyncService>();

            try
            {
                _migrationService.MigrateAllLibraries();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"数据迁移失败，已跳过自动迁移：{ex.Message}", "迁移提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            _libraryManager = ServiceProvider.GetRequiredService<LibraryManager>();
            _libraryManager.Initialize();
            AttachDataServiceObserver(_libraryManager.GetDataService());
            _libraryManager.LibrarySwitched += OnLibrarySwitched;

            _viewModel = ServiceProvider.GetRequiredService<MainViewModel>();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"初始化失败: {ex.Message}\n\n{ex}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        _dockWindow = new DockWindow();
        _dockWindow.OpenManagerRequested += ShowManagerWindow;
        _dockWindow.OpenInputRequested += ToggleMainWindow;

        _mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
        _mainWindow.DataContext = _viewModel;

        _managerWindow = new ManagerWindow(_viewModel!, HideManagerWindow);
        _managerWindow.SetLibraryManager(
            _libraryManager!,
            _configService!,
            ServiceProvider.GetRequiredService<AuthService>(),
            _syncService!);
        _managerWindow.Deactivated += OnManagerDeactivated;
        _viewModel!.QuickNoteSubmitted += OnQuickNoteSubmitted;

        _hotkeyService = new GlobalHotkeyService();
        _hotkeyService.Register(_dockWindow, ToggleMainWindow);

        _dockWindow.Show();
        StartDockStatusTimer();
        _ = RefreshDockStatusAsync();
        ScheduleAutoSync();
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
        if (activeWindow is StickyNoteWindow || activeWindow is SimpleNoteEditorWindow || activeWindow is SettingsWindow)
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
        if (_mainWindow == null) return;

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
        if (_dockWindow == null || _managerWindow == null) return;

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

    private async void OnQuickNoteSubmitted()
    {
        if (_viewModel != null)
        {
            await _viewModel.RefreshAfterQuickEditAsync(fromQuickCreate: true);
        }

        await RefreshDockStatusAsync();
        ScheduleAutoSync();
    }

    private async void OnLibrarySwitched(object? sender, EventArgs e)
    {
        if (_libraryManager != null)
        {
            try
            {
                var currentLibrary = _libraryManager.CurrentLibrary;
                if (currentLibrary != null)
                {
                    _migrationService?.MigrateLibrary(currentLibrary.Path);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"笔记库迁移失败: {ex.Message}", "迁移提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        if (_viewModel != null && _libraryManager != null)
        {
            var dataService = _libraryManager.GetDataService();
            AttachDataServiceObserver(dataService);
            _viewModel.UpdateDataService(dataService);
            await _viewModel.ReloadForLibrarySwitchAsync();
        }

        await RefreshDockStatusAsync();
        ScheduleAutoSync();
    }

    private void AttachDataServiceObserver(IDataService dataService)
    {
        if (_observedDataService != null)
        {
            _observedDataService.NotesChanged -= OnDataServiceNotesChanged;
        }

        _observedDataService = dataService;
        _observedDataService.NotesChanged += OnDataServiceNotesChanged;
    }

    private void OnDataServiceNotesChanged()
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            _ = RefreshDockStatusAsync();
            ScheduleAutoSync();
        });
    }

    private void ScheduleAutoSync()
    {
        if (_configService == null || !_configService.SyncEnabled || !_configService.AutoSync)
        {
            _autoSyncDebounceTimer?.Stop();
            return;
        }

        _autoSyncDebounceTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _autoSyncDebounceTimer.Tick -= OnAutoSyncDebounceTick;
        _autoSyncDebounceTimer.Tick += OnAutoSyncDebounceTick;

        _autoSyncDebounceTimer.Stop();
        _autoSyncDebounceTimer.Start();
    }

    private async void OnAutoSyncDebounceTick(object? sender, EventArgs e)
    {
        _autoSyncDebounceTimer?.Stop();
        await TriggerAutoSyncAsync();
    }

    private async Task TriggerAutoSyncAsync()
    {
        if (_syncService == null || _configService == null || _isAutoSyncRunning)
        {
            return;
        }

        if (!_configService.SyncEnabled || !_configService.AutoSync)
        {
            return;
        }

        _isAutoSyncRunning = true;

        try
        {
            var result = await _syncService.ManualSyncAsync();
            if (!result.Success)
            {
                Debug.WriteLine($"[Sync] Auto sync failed: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Sync] Auto sync exception: {ex.Message}");
        }
        finally
        {
            _isAutoSyncRunning = false;
        }
    }

    private void StartDockStatusTimer()
    {
        _dockStatusTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        _dockStatusTimer.Tick += async (_, _) => await RefreshDockStatusAsync();
        _dockStatusTimer.Start();
    }

    private async Task RefreshDockStatusAsync()
    {
        if (_dockWindow == null || _libraryManager == null) return;

        try
        {
            var notes = await _libraryManager.GetDataService().SearchNotesAsync(string.Empty, "全部", null, SortMode.CreatedDate);

            int overdue = 0;
            int today = 0;
            int tomorrow = 0;
            int other = 0;
            var todayDate = DateTime.Today;
            var tomorrowDate = todayDate.AddDays(1);

            foreach (var note in notes)
            {
                if (!note.TargetDate.HasValue)
                {
                    other++;
                    continue;
                }

                var target = note.TargetDate.Value.Date;
                if (target < todayDate) overdue++;
                else if (target == todayDate) today++;
                else if (target == tomorrowDate) tomorrow++;
                else other++;
            }

            _dockWindow.UpdateStatusDistribution(overdue, today, tomorrow, other);
        }
        catch
        {
            // Ignore transient read errors from the note store.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _dockStatusTimer?.Stop();
        _autoSyncDebounceTimer?.Stop();

        if (_observedDataService != null)
        {
            _observedDataService.NotesChanged -= OnDataServiceNotesChanged;
        }

        _hotkeyService?.Unregister();
        _mainWindow?.Close();
        _managerWindow?.Close();
        _dockWindow?.Close();
        base.OnExit(e);
    }
}
