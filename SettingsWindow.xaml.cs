using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using FlashNote.Services;
using FlashNote.ViewModels;

namespace FlashNote;

public partial class SettingsWindow : Window, INotifyPropertyChanged
{
    private readonly ConfigService _configService;
    private readonly AuthService _authService;
    private readonly SyncService _syncService;

    private string _selectedLanguage = "zh-CN";
    private string _selectedThemeId = "default";
    private string _userIdInput = string.Empty;
    private string _displayNameInput = string.Empty;
    private string _accessTokenInput = string.Empty;
    private string _accountStatusText = string.Empty;
    private bool _syncEnabled;
    private bool _autoSync;
    private string _syncRepositoryUrlInput = string.Empty;
    private string _syncRepositoryNameInput = "flash-note";
    private string _syncBranchInput = "master";
    private string _syncStatusText = "尚未执行同步。";
    private string _remoteRootPreview = string.Empty;
    private bool _isSyncRunning;

    public SettingsWindow(object dataContext, ConfigService configService, AuthService authService, SyncService syncService)
    {
        InitializeComponent();

        if (dataContext is not MainViewModel vm)
        {
            throw new InvalidOperationException("SettingsWindow requires MainViewModel as data context.");
        }

        MainViewModel = vm;
        _configService = configService;
        _authService = authService;
        _syncService = syncService;

        DataContext = this;
        LoadState();
    }

    public MainViewModel MainViewModel { get; }

    public string SelectedLanguage
    {
        get => _selectedLanguage;
        set { _selectedLanguage = value; OnPropertyChanged(); }
    }

    public string SelectedThemeId
    {
        get => _selectedThemeId;
        set { _selectedThemeId = value; OnPropertyChanged(); }
    }

    public string UserIdInput
    {
        get => _userIdInput;
        set { _userIdInput = value; OnPropertyChanged(); }
    }

    public string DisplayNameInput
    {
        get => _displayNameInput;
        set { _displayNameInput = value; OnPropertyChanged(); }
    }

    public string AccessTokenInput
    {
        get => _accessTokenInput;
        set { _accessTokenInput = value; OnPropertyChanged(); }
    }

    public string AccountStatusText
    {
        get => _accountStatusText;
        set { _accountStatusText = value; OnPropertyChanged(); }
    }

    public bool SyncEnabled
    {
        get => _syncEnabled;
        set { _syncEnabled = value; OnPropertyChanged(); }
    }

    public bool AutoSync
    {
        get => _autoSync;
        set { _autoSync = value; OnPropertyChanged(); }
    }

    public string SyncStatusText
    {
        get => _syncStatusText;
        set { _syncStatusText = value; OnPropertyChanged(); }
    }

    public string SyncRepositoryNameInput
    {
        get => _syncRepositoryNameInput;
        set { _syncRepositoryNameInput = value; OnPropertyChanged(); }
    }

    public string SyncRepositoryUrlInput
    {
        get => _syncRepositoryUrlInput;
        set { _syncRepositoryUrlInput = value; OnPropertyChanged(); }
    }

    public string SyncBranchInput
    {
        get => _syncBranchInput;
        set { _syncBranchInput = value; OnPropertyChanged(); }
    }

    public string RemoteRootPreview
    {
        get => _remoteRootPreview;
        set { _remoteRootPreview = value; OnPropertyChanged(); }
    }

    public bool CanManualSync => !_isSyncRunning;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void LoadState()
    {
        SelectedLanguage = _configService.Language;
        SelectedThemeId = _configService.ThemeId;
        SyncEnabled = _configService.SyncEnabled;
        AutoSync = _configService.AutoSync;
        SyncRepositoryUrlInput = _configService.SyncRepositoryUrl;
        SyncRepositoryNameInput = _configService.SyncRepositoryName;
        SyncBranchInput = _configService.SyncBranch;

        UserIdInput = _configService.Account.UserId;
        DisplayNameInput = _configService.Account.DisplayName;
        AccessTokenInput = string.Empty;
        RemoteRootPreview = $"同步目录：{_syncService.GetRemoteRootPreview()}";

        UpdateAccountStatus();
    }

    private void UpdateAccountStatus()
    {
        if (_authService.IsLoggedIn)
        {
            AccountStatusText = $"已登录：{_authService.CurrentDisplayName} ({_authService.CurrentUserId})，令牌：{_authService.TokenHint}";
        }
        else
        {
            AccountStatusText = "当前未登录。";
        }
    }

    private void OnSaveBasicClick(object sender, RoutedEventArgs e)
    {
        _configService.Language = SelectedLanguage;
        _configService.SaveConfig();
        if (Application.Current is App app)
        {
            app.ApplyLanguage(SelectedLanguage);
        }

        MessageBox.Show("基础设置已保存并生效。", "设置", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnSaveAppearanceClick(object sender, RoutedEventArgs e)
    {
        _configService.ThemeId = SelectedThemeId;
        _configService.SaveConfig();
        if (Application.Current is App app)
        {
            app.ApplyTheme(SelectedThemeId);
        }

        MessageBox.Show("外观设置已保存并生效。", "设置", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnSignInClick(object sender, RoutedEventArgs e)
    {
        if (_authService.TrySignIn(UserIdInput, DisplayNameInput, AccessTokenInput, out var error))
        {
            AccessTokenInput = string.Empty;
            RemoteRootPreview = $"同步目录：{_syncService.GetRemoteRootPreview()}";
            UpdateAccountStatus();
            MessageBox.Show("登录信息已更新。", "账户", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        MessageBox.Show(error, "账户", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        _authService.SignOut();
        AccessTokenInput = string.Empty;
        UserIdInput = string.Empty;
        DisplayNameInput = string.Empty;
        RemoteRootPreview = $"同步目录：{_syncService.GetRemoteRootPreview()}";
        UpdateAccountStatus();
        MessageBox.Show("已退出登录。", "账户", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnSyncOptionChanged(object sender, RoutedEventArgs e)
    {
        PersistSyncSettings();
    }

    private async void OnManualSyncClick(object sender, RoutedEventArgs e)
    {
        if (_isSyncRunning)
        {
            return;
        }

        _isSyncRunning = true;
        OnPropertyChanged(nameof(CanManualSync));
        SyncStatusText = "同步中...";
        try
        {
            PersistSyncSettings();
            var result = await _syncService.ManualSyncAsync();
            SyncStatusText = result.Message;
            if (!string.IsNullOrWhiteSpace(result.RemoteRoot))
            {
                RemoteRootPreview = $"同步目录：{result.RemoteRoot}";
            }

            if (!result.Success)
            {
                MessageBox.Show(result.Message, "同步", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            SyncStatusText = $"同步异常：{ex.Message}";
            MessageBox.Show(SyncStatusText, "同步", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isSyncRunning = false;
            OnPropertyChanged(nameof(CanManualSync));
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        PersistSyncSettings();
        Close();
    }

    private void PersistSyncSettings()
    {
        _configService.SyncEnabled = SyncEnabled;
        _configService.AutoSync = AutoSync;
        _configService.SyncRepositoryUrl = SyncRepositoryUrlInput;
        _configService.SyncRepositoryName = SyncRepositoryNameInput;
        _configService.SyncBranch = SyncBranchInput;
        _configService.SaveConfig();
        RemoteRootPreview = $"同步目录：{_syncService.GetRemoteRootPreview()}";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
