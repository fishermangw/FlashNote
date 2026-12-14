using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FlashNote.Services;

public class AuthService
{
    private readonly ConfigService _configService;
    private readonly string _tokenPath;
    private static readonly Regex UserIdPattern = new("^[A-Za-z0-9_\\-]{3,64}$", RegexOptions.Compiled);

    public AuthService(ConfigService configService)
    {
        _configService = configService;
        _tokenPath = Path.Combine(_configService.ConfigDirectory, "auth.token");
    }

    public bool IsLoggedIn =>
        !string.IsNullOrWhiteSpace(_configService.Account.UserId) &&
        !string.IsNullOrWhiteSpace(ReadToken());

    public string CurrentUserId => _configService.Account.UserId;

    public string CurrentDisplayName =>
        string.IsNullOrWhiteSpace(_configService.Account.DisplayName)
            ? _configService.Account.UserId
            : _configService.Account.DisplayName;

    public string TokenHint => _configService.Account.TokenHint;

    public bool TrySignIn(string userId, string displayName, string token, out string error)
    {
        error = string.Empty;

        var normalizedUserId = NormalizeUserId(userId);
        var normalizedDisplayName = string.IsNullOrWhiteSpace(displayName) ? normalizedUserId : displayName.Trim();
        var normalizedToken = token?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(normalizedUserId))
        {
            error = "用户 ID 不能为空。";
            return false;
        }

        if (!UserIdPattern.IsMatch(normalizedUserId))
        {
            error = "用户 ID 仅支持 3-64 位字母、数字、下划线和短横线。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(normalizedToken))
        {
            error = "访问令牌不能为空。";
            return false;
        }

        if (normalizedToken.Length < 20)
        {
            error = "访问令牌长度过短，请检查是否完整。";
            return false;
        }

        try
        {
            SaveToken(normalizedToken);
            _configService.Account.UserId = normalizedUserId;
            _configService.Account.DisplayName = normalizedDisplayName;
            _configService.Account.TokenHint = BuildTokenHint(normalizedToken);
            _configService.Account.LastLoginAt = DateTime.Now;
            _configService.SaveConfig();
            return true;
        }
        catch (Exception ex)
        {
            error = $"保存登录信息失败: {ex.Message}";
            return false;
        }
    }

    public void SignOut()
    {
        _configService.Account.UserId = string.Empty;
        _configService.Account.DisplayName = string.Empty;
        _configService.Account.TokenHint = string.Empty;
        _configService.Account.LastLoginAt = null;

        if (File.Exists(_tokenPath))
        {
            File.Delete(_tokenPath);
        }

        _configService.SaveConfig();
    }

    public string ReadToken()
    {
        if (!File.Exists(_tokenPath))
        {
            return string.Empty;
        }

        try
        {
            var payload = File.ReadAllText(_tokenPath);
            if (string.IsNullOrWhiteSpace(payload))
            {
                return string.Empty;
            }

            var bytes = Convert.FromBase64String(payload);
            var decrypted = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch
        {
            return string.Empty;
        }
    }

    private void SaveToken(string token)
    {
        var plaintext = Encoding.UTF8.GetBytes(token);
        var protectedBytes = ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser);
        var payload = Convert.ToBase64String(protectedBytes);
        File.WriteAllText(_tokenPath, payload);
    }

    private static string BuildTokenHint(string token)
    {
        var trimmed = token.Trim();
        if (trimmed.Length <= 6)
        {
            return "******";
        }

        return $"{trimmed[..3]}...{trimmed[^3..]}";
    }

    private static string NormalizeUserId(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return string.Empty;
        }

        var trimmed = userId.Trim();
        if (trimmed.Contains('@'))
        {
            trimmed = trimmed.Split('@', 2, StringSplitOptions.TrimEntries)[0];
        }

        return new string(trimmed.Where(c => c != ' ').ToArray());
    }
}
