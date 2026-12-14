using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FlashNote.Models;
using FlashNote.Services;
using FlashNote.ViewModels;

namespace FlashNote;

public partial class SettingsWindow : Window
{
    private readonly ConfigService _config;
    private readonly AuthService _auth;
    private readonly SyncService _sync;
    private readonly MainViewModel _viewModel;
    private LibraryInfo? _selectedLibrary;
    private bool _busy;
    private static App CurrentApp => (App)Application.Current;

    public SettingsWindow(object dataContext, ConfigService configService, AuthService authService, SyncService syncService)
    {
        InitializeComponent();
        _viewModel = (MainViewModel)dataContext;
        _config = configService;
        _auth = authService;
        _sync = syncService;

        // Only explicit save actions write settings. Loading the controls never fires saves.
        HotkeyBox.Text = _config.Hotkey;
        InheritTagBox.IsChecked = _config.InheritTag;
        SubmitOnDateBox.IsChecked = _config.SubmitOnDate;
        RemindersBox.IsChecked = _config.EnableReminders;
        ThemeBox.SelectedValue = _config.ThemeId;
        SizeSlider.Value = _config.NoteFontSize;
        AutoBackupBox.IsChecked = _config.AutoBackup;
        LoadAccount();
        LoadSyncSettings();
    }

    private void LoadAccount()
    {
        UserIdBox.Text = _auth.CurrentUserId;
        DisplayNameBox.Text = _config.Account.DisplayName;
        TokenBox.Clear();
        AccountStatus.Text = _auth.IsLoggedIn
            ? $"已保存 {_auth.CurrentDisplayName} 的凭据，同步前会再次验证。"
            : string.IsNullOrWhiteSpace(_auth.CurrentUserId)
                ? "尚未登录。仅使用本地功能无需账户。"
                : "请重新输入令牌并验证身份，再按笔记库开启同步。";
    }

    private void LoadSyncSettings()
    {
        UrlBox.Text = _config.SyncRepositoryUrl;
        RepoBox.Text = _config.SyncRepositoryName;
        BranchBox.Text = _config.SyncBranch;
        SyncBox.IsChecked = _config.SyncEnabled;
        AutoSyncBox.IsChecked = _config.AutoSync;
        _selectedLibrary = _config.GetCurrentLibrary();
        AllowLibraryBox.IsEnabled = _selectedLibrary != null;
        AllowLibraryBox.IsChecked = _selectedLibrary?.SyncEnabled == true;
        AllowLibraryLabel.Text = $"允许同步当前库「{_selectedLibrary?.Name}」";
        AllowLibraryLabel.ToolTip = AllowLibraryLabel.Text;
        var allowed = _config.Libraries.Where(l => l.SyncEnabled).ToList();
        LibrarySummary.Text = allowed.Count == 0
            ? "目前没有已授权的笔记库。"
            : $"已授权 {allowed.Count} 个库。更改仓库或分支会影响全部已授权库。";
    }

    public void ShowStatus(string message, bool success = true)
    {
        Status.Text = success ? message : "未完成 · " + message;
    }

    private void OnSaveBasicClick(object sender, RoutedEventArgs e)
    {
        var hotkey = HotkeyBox.Text.Trim();
        if (!GlobalHotkeyService.IsValidShortcut(hotkey))
        {
            ShowStatus("快捷键格式无效，请使用 Shift+Space 或 Ctrl、Alt 加字母、数字或空格的组合。", false);
            return;
        }

        var previous = (_config.Hotkey, _config.InheritTag, _config.SubmitOnDate,
            _config.EnableReminders, _config.ThemeId, _config.NoteFontSize);
        if (!CurrentApp.TrySetHotkey(hotkey))
        {
            ShowStatus("此快捷键可能已被占用，请换一个组合。", false);
            return;
        }

        try
        {
            _config.Hotkey = hotkey;
            _config.InheritTag = InheritTagBox.IsChecked == true;
            _config.SubmitOnDate = SubmitOnDateBox.IsChecked == true;
            _config.EnableReminders = RemindersBox.IsChecked == true;
            _config.ThemeId = ThemeBox.SelectedValue as string ?? "default";
            _config.NoteFontSize = SizeSlider.Value;
            _config.SaveConfig();
        }
        catch (Exception)
        {
            (_config.Hotkey, _config.InheritTag, _config.SubmitOnDate,
                _config.EnableReminders, _config.ThemeId, _config.NoteFontSize) = previous;
            CurrentApp.TrySetHotkey(_config.Hotkey);
            ShowStatus("无法保存常规设置，请检查配置目录的写入权限。", false);
            return;
        }
        CurrentApp.ApplyTheme(_config.ThemeId);
        _viewModel.RefreshFontSize();
        ShowStatus("常规设置已保存。");
    }

    private void OnSaveBackupClick(object sender, RoutedEventArgs e)
    {
        bool previous = _config.AutoBackup;
        try
        {
            _config.AutoBackup = AutoBackupBox.IsChecked == true;
            _config.SaveConfig();
            ShowStatus("备份设置已保存。");
        }
        catch (Exception)
        {
            _config.AutoBackup = previous;
            ShowStatus("无法保存备份设置，请检查配置目录的写入权限。", false);
        }
    }

    private async void OnSignInClick(object sender, RoutedEventArgs e)
    {
        await RunAsync("正在向 Gitee 验证身份…", async () =>
        {
            var verification = _auth.TrySignInAsync(UserIdBox.Text, DisplayNameBox.Text, TokenBox.Password);
            TokenBox.Clear();
            var result = await verification;
            if (!result.Success)
            {
                ShowStatus(result.Error, false);
                return;
            }
            LoadAccount();
            LoadSyncSettings();
            ShowStatus("身份已验证。请在云同步页检查已授权的笔记库。");
        });
    }

    private void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _auth.SignOut();
            ShowStatus("已退出登录并关闭同步。云端仓库和本地笔记仍保留。");
        }
        catch (Exception)
        {
            ShowStatus("清理未完成，请检查本地权限，并在 Gitee 撤销该令牌。", false);
        }
        LoadAccount();
        LoadSyncSettings();
    }

    private bool SaveSyncSettings(bool requireSync)
    {
        if (!ReferenceEquals(_selectedLibrary, _config.GetCurrentLibrary()))
        {
            LoadSyncSettings();
            ShowStatus("当前笔记库已改变，请重新确认同步授权。", false);
            return false;
        }

        var enable = SyncBox.IsChecked == true;
        var allowCurrent = AllowLibraryBox.IsChecked == true;
        var url = UrlBox.Text.Trim();
        var repo = RepoBox.Text.Trim();
        var branch = BranchBox.Text.Trim();
        if (requireSync && !enable)
        {
            ShowStatus("请先勾选启用云同步。", false);
            return false;
        }
        if (enable || (allowCurrent && _selectedLibrary?.SyncEnabled == false))
        {
            if (!_auth.IsLoggedIn)
            {
                ShowStatus("请先在账户页验证 Gitee 身份。", false);
                return false;
            }
            var secret = _auth.ReadToken();
            if (secret.Length > 0 && (url.Contains(secret) || repo.Contains(secret) || branch.Contains(secret)))
            {
                ShowStatus("请仅在令牌框填写访问令牌。", false);
                return false;
            }
            if (!SyncService.ValidateSettings(_auth.CurrentUserId, url, repo, branch, out var error))
            {
                ShowStatus(error, false);
                return false;
            }
        }

        var old = (_config.SyncEnabled, _config.AutoSync, _config.SyncRepositoryUrl,
            _config.SyncRepositoryName, _config.SyncBranch);
        var wasAllowed = _selectedLibrary?.SyncEnabled == true;
        var changeTarget = enable && (url != old.SyncRepositoryUrl || repo != old.SyncRepositoryName || branch != old.SyncBranch);
        var allowed = _config.Libraries.Where(l => l == _selectedLibrary ? allowCurrent : l.SyncEnabled).ToArray();
        if (allowed.Length > 0 && (changeTarget || (enable && !old.SyncEnabled) || (allowCurrent && !wasAllowed)))
        {
            // Disabled sync keeps the old destination. Do not allow new consent for unsaved settings.
            if (!enable)
            {
                ShowStatus("请先勾选启用云同步，再授权新笔记库。", false);
                return false;
            }
            var destination = url.Length == 0 ? $"https://gitee.com/{_auth.CurrentUserId}/{repo}.git" : url;
            var summary = $"目标仓库  {destination}\n分支  {branch}\n自动同步  " +
                (AutoSyncBox.IsChecked == true ? "开启" : "关闭") +
                $"\n\n共 {allowed.Length} 个笔记库\n" + string.Join("\n", allowed.Select(l => "• " + l.Name));
            var confirm = new ReviewWindow(this, "确认云同步范围",
                "将同步下列库的名称、正文、回收站、引用图片、标签和自定义字段。如仓库不存在，首次同步会尝试创建私有仓库。内容可能长期保留在 Git 历史中。",
                [new ReviewItem("本次授权范围", summary)], "确认授权", left: "同步目标和笔记库");
            if (confirm.ShowDialog() != true) return false;
        }

        try
        {
            if (enable)
            {
                _config.SyncRepositoryUrl = url;
                _config.SyncRepositoryName = repo;
                _config.SyncBranch = branch;
            }
            _config.SyncEnabled = enable;
            _config.AutoSync = enable && AutoSyncBox.IsChecked == true;
            if (_selectedLibrary != null) _selectedLibrary.SyncEnabled = allowCurrent;
            // A fallback configuration must not resurrect a revoked upload permission.
            _config.SaveConfig(scrubBackup: true);
        }
        catch (Exception)
        {
            (_config.SyncEnabled, _config.AutoSync, _config.SyncRepositoryUrl,
                _config.SyncRepositoryName, _config.SyncBranch) = old;
            if (_selectedLibrary != null) _selectedLibrary.SyncEnabled = wasAllowed;
            ShowStatus("无法保存同步设置，请检查配置目录的写入权限。", false);
            return false;
        }
        LoadSyncSettings();
        return true;
    }

    private void OnSaveSyncClick(object sender, RoutedEventArgs e)
    {
        if (SaveSyncSettings(requireSync: false))
            ShowStatus(_config.SyncEnabled ? "同步设置已保存。" : "已关闭云同步，保留原有仓库配置。");
    }

    private async void OnManualSyncClick(object sender, RoutedEventArgs e)
    {
        if (!SaveSyncSettings(requireSync: true)) return;
        if (!_config.Libraries.Any(l => l.SyncEnabled))
        {
            ShowStatus("请先授权要同步的笔记库。", false);
            return;
        }
        await RunAsync("正在同步，请稍候…", async () =>
        {
            var result = await _sync.ManualSyncAsync();
            ShowStatus(result.Message, result.Success);
        });
    }

    private async void OnManageLibraryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string action }) return;
        if (action == "cloud" && !SaveSyncSettings(requireSync: true)) return;
        await RunAsync("正在处理笔记库…", async () =>
        {
            await CurrentApp.ManageLibraryAsync(action, this);
            LoadSyncSettings();
        });
    }

    private async Task RunAsync(string message, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        Tabs.IsEnabled = false;
        ShowStatus(message);
        try
        {
            await action();
            if (Status.Text == message) ShowStatus(string.Empty);
        }
        catch (Exception)
        {
            ShowStatus("操作未完成，请检查本地写入权限或网络连接。", false);
        }
        finally
        {
            _busy = false;
            Tabs.IsEnabled = true;
        }
    }

    private void OnClosingSettings(object sender, CancelEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
            ShowStatus("请等待当前操作结束后再关闭。");
            return;
        }
        TokenBox.Clear();
    }
}
