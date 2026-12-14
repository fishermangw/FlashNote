using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FlashNote.Services;

public class AuthService
{
    private const string Format = "v2.";
    private readonly ConfigService _configService;
    private readonly string _tokenPath;
    private static readonly Regex UserIdPattern = new(@"\A[A-Za-z0-9_-]{3,64}\z", RegexOptions.Compiled);

    public AuthService(ConfigService configService)
    {
        _configService = configService;
        _tokenPath = Path.Combine(_configService.ConfigDirectory, "auth.token");
    }

    // This describes local availability only. Sync verifies the identity again before transfer.
    public bool IsLoggedIn => !string.IsNullOrEmpty(ReadToken());
    public string CurrentUserId => _configService.Account.UserId;
    public string CurrentDisplayName => string.IsNullOrWhiteSpace(_configService.Account.DisplayName)
        ? CurrentUserId : _configService.Account.DisplayName;

    // Never disclose or persist any part of a token, including a prefix or suffix.
    public string TokenHint => string.Empty;

    public bool TrySignIn(string userId, string displayName, string token, out string error)
    {
        // Compatibility for synchronous callers. The settings window uses the async API.
        var result = Task.Run(() => TrySignInAsync(userId, displayName, token)).GetAwaiter().GetResult();
        error = result.Error;
        return result.Success;
    }

    public async Task<(bool Success, string Error)> TrySignInAsync(string userId, string displayName, string token)
    {
        var id = userId?.Trim() ?? string.Empty;
        var name = displayName?.Trim() ?? string.Empty;
        var secret = token?.Trim() ?? string.Empty;
        if (!UserIdPattern.IsMatch(id))
            return (false, "请输入 Gitee 个人主页中的用户 ID，支持 3 至 64 位字母、数字、下划线和短横线。");
        if (name.Length > 64 || name.Any(char.IsControl))
            return (false, "显示名称请使用不超过 64 个字符的单行文本。");
        if (secret.Length is < 20 or > 512 || Regex.IsMatch(secret, @"[^\x21-\x7e]"))
            return (false, "请检查访问令牌是否完整，且未包含空格。");

        if (name.Contains(secret, StringComparison.Ordinal) || id.Contains(secret, StringComparison.Ordinal))
            return (false, "请仅在令牌框中填写访问令牌。");

        try
        {
            if (!await SyncService.VerifyAccountAsync(id, secret))
                return (false, "Gitee 未确认该身份。请核对用户 ID、令牌有效期和账户读取权限。");
        }
        catch (Exception)
        {
            return (false, "无法连接 Gitee 完成身份验证。请检查网络后重试。");
        }

        try
        {
            SaveVerifiedAccount(id, name, secret);
            return (true, string.Empty);
        }
        catch (Exception)
        {
            return (false, "验证成功，但无法安全保存账户。请检查本地配置目录的写入权限。");
        }
    }

    private void SaveVerifiedAccount(string id, string name, string token)
    {
        if (LibraryIO.IsLink(_tokenPath) || (File.Exists(_tokenPath) && new FileInfo(_tokenPath).Length > 16384))
            throw new IOException();
        var previous = File.Exists(_tokenPath) ? File.ReadAllText(_tokenPath) : null;
        var account = _configService.Account;
        var old = (account.UserId, account.DisplayName, account.LastLoginAt,
            _configService.SyncEnabled, _configService.AutoSync, _configService.SyncRepositoryUrl);

        var accountChanged = !string.Equals(id, account.UserId, StringComparison.OrdinalIgnoreCase);
        var authorizedLibraries = _configService.Libraries.Where(l => l.SyncEnabled).ToArray();
        byte[] plaintext = Encoding.UTF8.GetBytes(token);
        try
        {
            var data = ProtectedData.Protect(plaintext, Entropy(id), DataProtectionScope.CurrentUser);
            LibraryIO.AtomicWrite(_tokenPath, Format + Convert.ToBase64String(data));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        try
        {
            // An account switch or upgrade must never authorize uploads to a new destination.
            if (accountChanged || previous?.StartsWith(Format, StringComparison.Ordinal) != true)
            {
                _configService.SyncEnabled = false;
                _configService.AutoSync = false;
                foreach (var library in authorizedLibraries) library.SyncEnabled = false;
                if (accountChanged)
                    _configService.SyncRepositoryUrl = string.Empty;
            }
            account.UserId = id;
            account.DisplayName = name;
            account.LastLoginAt = DateTime.Now;
            _configService.SaveConfig(scrubBackup: true);
        }
        catch
        {
            (account.UserId, account.DisplayName, account.LastLoginAt,
                _configService.SyncEnabled, _configService.AutoSync, _configService.SyncRepositoryUrl) = old;
            foreach (var library in authorizedLibraries) library.SyncEnabled = true;
            if (previous == null) File.Delete(_tokenPath);
            else LibraryIO.AtomicWrite(_tokenPath, previous);
            throw;
        }
    }

    public void SignOut()
    {
        _configService.SyncEnabled = false;
        _configService.AutoSync = false;
        _configService.SyncRepositoryUrl = string.Empty;
        foreach (var library in _configService.Libraries) library.SyncEnabled = false;
        _configService.Account.UserId = string.Empty;
        _configService.Account.DisplayName = string.Empty;
        _configService.Account.LastLoginAt = null;
        try
        {
            if (LibraryIO.IsLink(_tokenPath)) throw new IOException();
            File.Delete(_tokenPath);
        }
        finally
        {
            _configService.SaveConfig(scrubBackup: true);
        }
    }

    public string ReadToken()
    {
        try
        {
            var id = CurrentUserId;
            if (string.IsNullOrWhiteSpace(id) || !UserIdPattern.IsMatch(id)
                || !File.Exists(_tokenPath) || LibraryIO.IsLink(_tokenPath)
                || new FileInfo(_tokenPath).Length > 16384)
                return string.Empty;

            // Legacy ciphertext has no account binding. Require a fresh verified sign-in.
            var payload = File.ReadAllText(_tokenPath);
            if (!payload.StartsWith(Format, StringComparison.Ordinal)) return string.Empty;
            var data = Convert.FromBase64String(payload[Format.Length..]);
            var plaintext = ProtectedData.Unprotect(data, Entropy(id), DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plaintext); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static byte[] Entropy(string id) => Encoding.UTF8.GetBytes("FlashNote/Gitee/" + id.ToLowerInvariant());
}
