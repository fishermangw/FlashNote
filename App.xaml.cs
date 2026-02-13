using System;
using System.Linq;
using System.Windows;
using FlashNote.ViewModels;
using FlashNote.Services;
using Microsoft.Extensions.DependencyInjection; // Added

namespace FlashNote;

public partial class App : System.Windows.Application
{
    private DockWindow? _dockWindow;
    private MainWindow? _mainWindow;
    private ManagerWindow? _managerWindow;
    private MainViewModel? _viewModel;
    private GlobalHotkeyService? _hotkeyService;
    
    // 新增：配置和笔记库管理
    private ConfigService? _configService;
    private LibraryManager? _libraryManager;

    // 新增：依赖注入容器
    public IServiceProvider ServiceProvider { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        
        var serviceCollection = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        ConfigureServices(serviceCollection);
        ServiceProvider = serviceCollection.BuildServiceProvider();

        InitializeApplication();
    }

    private void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
    {
        // Services
        services.AddSingleton<ConfigService>();
        services.AddSingleton<IDataService, DataService>();
        services.AddSingleton<LibraryManager>();
        services.AddSingleton<GlobalHotkeyService>();
        services.AddSingleton<ITagService, TagService>();

        // ViewModels
        services.AddTransient<MainViewModel>();

        // Windows (Transient or Singleton depending on usage)
        services.AddTransient<MainWindow>();
        services.AddTransient<ManagerWindow>();
    }

    private void InitializeApplication()
    {
        try
        {
            // 1. 获取服务
            _configService = ServiceProvider.GetRequiredService<ConfigService>();
            
            // 加载配置
            _configService.LoadConfig();
            
            // 2. 初始化笔记库管理器
            _libraryManager = ServiceProvider.GetRequiredService<LibraryManager>();
            _libraryManager.Initialize();
            
            // 3. 获取ViewModel (MainViewModel构造函数会自动注入IDataService)
            _viewModel = ServiceProvider.GetRequiredService<MainViewModel>();
            
            // 4. 订阅笔记库切换事件
            _libraryManager.LibrarySwitched += OnLibrarySwitched;
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"初始化失败：{ex.Message}\n\n详细信息：{ex}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        
        // 创建DockWindow (无参构造)
        _dockWindow = new DockWindow(); 
        
        // 订阅Dock事件
        _dockWindow.OpenManagerRequested += ShowManagerWindow;
        _dockWindow.OpenInputRequested += ToggleMainWindow;
        
        // 从DI容器获取MainWindow
        _mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
        _mainWindow.DataContext = _viewModel;
        
        // ManagerWindow需要特殊处理，因为它的构造函数需要viewModel和onClose action
        // 这里我们手动创建，或者需要调整ManagerWindow的构造函数以支持DI
        // 暂时保持手动创建，但注入依赖
        _managerWindow = new ManagerWindow(_viewModel, HideManagerWindow);
        _managerWindow.SetLibraryManager(_libraryManager, _configService);

        
        // 订阅失去焦点事件，点击外部自动隐藏管理窗口
        // 使用延迟检查避免拖拽便签时误关闭
        _managerWindow.Deactivated += async (s, e) =>
        {
            if (!_managerWindow.IsVisible) return;
            
            // 延迟检查，给新窗口时间激活
            await System.Threading.Tasks.Task.Delay(100);
            
            // 检查当前激活的窗口
            var activeWindow = System.Windows.Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.IsActive);
            
            // 如果激活的是便签窗口，不隐藏管理窗口
            if (activeWindow is StickyNoteWindow)
            {
                return;
            }
            
            // 如果没有任何窗口激活（点击了外部），隐藏管理窗口
            if (activeWindow == null || (!object.ReferenceEquals(activeWindow, _managerWindow)))
            {
                _managerWindow.HideWindow();
            }
        };
        
        _hotkeyService = new GlobalHotkeyService();
        _hotkeyService.Register(_dockWindow, ToggleMainWindow);
        
        _dockWindow.Show();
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
            _mainWindow.Show();
            _mainWindow.Activate();
        }
    }

    private void ShowManagerWindow()
    {
        if (_dockWindow != null && _managerWindow != null)
        {
            // 切换逻辑：如果已显示则隐藏，否则显示
            if (_managerWindow.IsVisible)
            {
                _managerWindow.HideWindow();
            }
            else
            {
                _managerWindow.ShowAt(_dockWindow);
            }
        }
    }

    private void HideManagerWindow()
    {
        _managerWindow?.HideWindow();
    }
    
    private void OnLibrarySwitched(object? sender, EventArgs e)
    {
        // 笔记库切换后，更新ViewModel的数据服务并重新加载笔记
        if (_viewModel != null && _libraryManager != null)
        {
            // 笔记库切换后，通知ViewModel刷新数据
            // 注意：因为IDataService是单例引用，SetLibraryPath已经更新了内部路径，
            // 不需要重新注入DataService，直接调用加载方法即可。
            // 但如果 ViewModel 缓存了某些状态，可能需要刷新。
            // 检查 MainViewModel 是否有 UpdateDataService 方法，如果没有，可能需要新增一个 Refresh 方法
            // 假设 MainViewModel 有 UpdateDataService，我们改成直接 Reload
            // _viewModel.ReloadNotes(); // 假设有这个方法
            
            // 兼容现有代码：调用 UpdateDataService，虽然传入的是同一个实例
             var newDataService = _libraryManager.GetDataService();
            _viewModel.UpdateDataService(newDataService);
        }
    }


    protected override void OnExit(ExitEventArgs e)
    {
        _hotkeyService?.Unregister();
        _mainWindow?.Close();
        _managerWindow?.Close();
        _dockWindow?.Close();
        base.OnExit(e);
    }
}
