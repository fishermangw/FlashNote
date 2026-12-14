using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FlashNote.Models;

namespace FlashNote.Services;

public class SyncService
{
    private static readonly Regex GiteeRepoRegex = new(
        @"^https?://gitee\.com/(?<user>[A-Za-z0-9_\-]+)/(?<repo>[A-Za-z0-9_\-.]+?)(?:\.git)?/?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ConfigService _configService;
    private readonly AuthService _authService;

    public SyncService(ConfigService configService, AuthService authService)
    {
        _configService = configService;
        _authService = authService;
    }

    public string GetRemoteRootPreview()
    {
        var identity = ResolveRepoIdentity();
        if (string.IsNullOrWhiteSpace(identity.UserId))
        {
            return "登录后使用个人仓库，或指定 Gitee 仓库 URL。";
        }

        var remoteUrl = BuildRemoteUrl(identity.UserId, identity.RepoName, null, withToken: false);
        var cache = GetCacheDirectory(identity.UserId, identity.RepoName);
        return $"Gitee: {remoteUrl} | 缓存: {cache}";
    }

    public async Task<SyncResult> ManualSyncAsync()
    {
        if (!_configService.SyncEnabled)
        {
            return SyncResult.Fail("同步未启用，请先在设置中开启。", string.Empty);
        }

        if (!_authService.IsLoggedIn)
        {
            return SyncResult.Fail("请先登录账号再执行同步。", string.Empty);
        }

        var token = _authService.ReadToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            return SyncResult.Fail("未检测到访问令牌，请重新登录。", string.Empty);
        }

        return await RunSyncWithRetryAsync(token.Trim());
    }

    private async Task<SyncResult> RunSyncWithRetryAsync(string token)
    {
        Exception? lastError = null;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return await RunSyncAsync(token);
            }
            catch (IOException ex)
            {
                lastError = ex;
                await Task.Delay(200 * attempt);
            }
            catch (UnauthorizedAccessException ex)
            {
                lastError = ex;
                await Task.Delay(200 * attempt);
            }
            catch (HttpRequestException ex)
            {
                lastError = ex;
                await Task.Delay(200 * attempt);
            }
            catch (InvalidOperationException ex)
            {
                lastError = ex;
                await Task.Delay(200 * attempt);
            }
        }

        var identity = ResolveRepoIdentity();
        var cache = GetCacheDirectory(identity.UserId, identity.RepoName);
        return SyncResult.Fail($"同步失败：{lastError?.Message ?? "未知错误"}", cache);
    }

    private async Task<SyncResult> RunSyncAsync(string token)
    {
        var identity = ResolveRepoIdentity();
        if (string.IsNullOrWhiteSpace(identity.UserId) || string.IsNullOrWhiteSpace(identity.RepoName))
        {
            return SyncResult.Fail("同步配置不完整，请检查账号和仓库配置。", string.Empty);
        }

        await EnsureRemoteRepositoryExistsAsync(identity.UserId, identity.RepoName, token);

        var cacheDir = GetCacheDirectory(identity.UserId, identity.RepoName);
        var remoteUrl = BuildRemoteUrl(identity.UserId, identity.RepoName, null, withToken: false);
        var remoteUrlWithToken = BuildRemoteUrl(identity.UserId, identity.RepoName, token, withToken: true);

        EnsureGitInstalled(token);
        EnsureRepositoryReady(cacheDir, remoteUrl, remoteUrlWithToken, token);

        var branch = DetermineSyncBranch(cacheDir, remoteUrlWithToken, _configService.SyncBranch, token);
        PullLatest(cacheDir, remoteUrlWithToken, branch, token);

        var repoDataRoot = Path.Combine(cacheDir, "users", identity.UserId, "libraries");
        Directory.CreateDirectory(repoDataRoot);

        var stats = SyncAllLibraries(repoDataRoot);
        CommitAndPush(cacheDir, remoteUrlWithToken, branch, stats, token);

        var status = $"同步完成：推送 {stats.Pushed}，拉取 {stats.Pulled}，冲突 {stats.Conflicts}，跳过 {stats.Skipped}";
        return stats.Errors.Count == 0
            ? SyncResult.Ok(status, cacheDir)
            : SyncResult.Fail($"{status}；异常 {stats.Errors.Count} 项（{string.Join(" | ", stats.Errors)}）", cacheDir);
    }

    private async Task EnsureRemoteRepositoryExistsAsync(string userId, string repoName, string token)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        var getUrl = $"https://gitee.com/api/v5/repos/{userId}/{repoName}?access_token={Uri.EscapeDataString(token)}";
        using var getResp = await client.GetAsync(getUrl);
        if (getResp.IsSuccessStatusCode)
        {
            EnsurePrivateRepository(await getResp.Content.ReadAsStringAsync());
            return;
        }

        if (getResp.StatusCode != HttpStatusCode.NotFound)
        {
            var body = await getResp.Content.ReadAsStringAsync();
            throw new HttpRequestException($"检查仓库失败：{TrimBody(body)}");
        }

        var createUrl = "https://gitee.com/api/v5/user/repos";
        var form = new Dictionary<string, string>
        {
            ["access_token"] = token,
            ["name"] = repoName,
            ["private"] = "true",
            ["auto_init"] = "true",
            ["description"] = "FlashNote sync repository"
        };

        using var postResp = await client.PostAsync(createUrl, new FormUrlEncodedContent(form));
        if (postResp.IsSuccessStatusCode)
        {
            EnsurePrivateRepository(await postResp.Content.ReadAsStringAsync());
            return;
        }

        var postBody = await postResp.Content.ReadAsStringAsync();
        throw new HttpRequestException($"创建仓库失败：{TrimBody(postBody)}");
    }

    private static void EnsurePrivateRepository(string response)
    {
        using var repo = JsonDocument.Parse(response);
        if (!repo.RootElement.TryGetProperty("private", out var isPrivate) ||
            isPrivate.ValueKind != JsonValueKind.True)
        {
            throw new InvalidOperationException("无法确认目标仓库为私有仓库，已停止同步以保护笔记。");
        }
    }

    private SyncStats SyncAllLibraries(string repoDataRoot)
    {
        var totalPushed = 0;
        var totalPulled = 0;
        var totalConflicts = 0;
        var totalSkipped = 0;
        var errors = new List<string>();

        foreach (var library in _configService.Libraries)
        {
            try
            {
                var stats = SyncLibrary(library, repoDataRoot);
                totalPushed += stats.Pushed;
                totalPulled += stats.Pulled;
                totalConflicts += stats.Conflicts;
                totalSkipped += stats.Skipped;
            }
            catch (Exception ex)
            {
                errors.Add($"{library.Name}: {ex.Message}");
            }
        }

        return new SyncStats(totalPushed, totalPulled, totalConflicts, totalSkipped, errors);
    }

    private static LibrarySyncStats SyncLibrary(LibraryInfo library, string repoDataRoot)
    {
        var localNotesDir = Path.Combine(library.Path, "Notes");
        var localConflictDir = Path.Combine(library.Path, "conflicts");
        var remoteLibraryDir = Path.Combine(repoDataRoot, library.Id);
        var remoteNotesDir = Path.Combine(remoteLibraryDir, "notes");
        var remoteConflictDir = Path.Combine(remoteLibraryDir, "conflicts");

        Directory.CreateDirectory(localNotesDir);
        Directory.CreateDirectory(localConflictDir);
        Directory.CreateDirectory(remoteNotesDir);
        Directory.CreateDirectory(remoteConflictDir);

        var localMap = LoadSnapshots(localNotesDir);
        var remoteMap = LoadSnapshots(remoteNotesDir);

        var pushed = 0;
        var pulled = 0;
        var conflicts = 0;
        var skipped = 0;

        var allIds = new HashSet<string>(localMap.Keys, StringComparer.OrdinalIgnoreCase);
        allIds.UnionWith(remoteMap.Keys);

        foreach (var id in allIds)
        {
            var hasLocal = localMap.TryGetValue(id, out var local);
            var hasRemote = remoteMap.TryGetValue(id, out var remote);

            if (hasLocal && !hasRemote)
            {
                CopyWithRetry(local!.FilePath, Path.Combine(remoteNotesDir, $"{id}.md"), overwrite: true);
                pushed++;
                continue;
            }

            if (!hasLocal && hasRemote)
            {
                CopyWithRetry(remote!.FilePath, Path.Combine(localNotesDir, $"{id}.md"), overwrite: true);
                pulled++;
                continue;
            }

            if (local == null || remote == null)
            {
                skipped++;
                continue;
            }

            if (local.ContentHash == remote.ContentHash)
            {
                skipped++;
                continue;
            }

            var freshness = CompareFreshness(local, remote);
            if (freshness > 0)
            {
                BackupIfExists(remote.FilePath, Path.Combine(remoteConflictDir, BuildConflictFileName(id, "remote")));
                CopyWithRetry(local.FilePath, remote.FilePath, overwrite: true);
                conflicts++;
                pushed++;
                continue;
            }

            if (freshness < 0)
            {
                BackupIfExists(local.FilePath, Path.Combine(localConflictDir, BuildConflictFileName(id, "local")));
                CopyWithRetry(remote.FilePath, local.FilePath, overwrite: true);
                conflicts++;
                pulled++;
                continue;
            }

            BackupIfExists(remote.FilePath, Path.Combine(remoteConflictDir, BuildConflictFileName(id, "remote")));
            BackupIfExists(local.FilePath, Path.Combine(localConflictDir, BuildConflictFileName(id, "local")));
            CopyWithRetry(local.FilePath, remote.FilePath, overwrite: true);
            conflicts++;
            pushed++;
        }

        return new LibrarySyncStats(pushed, pulled, conflicts, skipped);
    }

    private static Dictionary<string, NoteSnapshot> LoadSnapshots(string dir)
    {
        var map = new Dictionary<string, NoteSnapshot>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.GetFiles(dir, "*.md", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var snapshot = ReadSnapshot(file);
                if (snapshot == null)
                {
                    continue;
                }

                if (!map.TryGetValue(snapshot.Id, out var existing) || CompareFreshness(snapshot, existing) >= 0)
                {
                    map[snapshot.Id] = snapshot;
                }
            }
            catch
            {
                // skip invalid files
            }
        }

        return map;
    }

    private static NoteSnapshot? ReadSnapshot(string file)
    {
        var content = File.ReadAllText(file, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var id = Path.GetFileNameWithoutExtension(file);
        var version = 1;
        var updatedAt = File.GetLastWriteTime(file);

        var lines = content.Replace("\r\n", "\n").Split('\n');
        if (lines.Length >= 3 && lines[0].Trim() == "---")
        {
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line == "---")
                {
                    break;
                }

                var parts = lines[i].Split(new[] { ':' }, 2);
                if (parts.Length != 2)
                {
                    continue;
                }

                var key = parts[0].Trim().ToLowerInvariant();
                var value = parts[1].Trim();

                switch (key)
                {
                    case "id":
                        if (!string.IsNullOrWhiteSpace(value)) id = value;
                        break;
                    case "version":
                        if (int.TryParse(value, out var v) && v > 0) version = v;
                        break;
                    case "updated":
                        if (DateTime.TryParse(value, out var u)) updatedAt = u;
                        break;
                }
            }
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        return new NoteSnapshot(id, file, version, updatedAt, hash);
    }

    private static int CompareFreshness(NoteSnapshot left, NoteSnapshot right)
    {
        var versionCompare = left.Version.CompareTo(right.Version);
        if (versionCompare != 0)
        {
            return versionCompare;
        }

        return left.UpdatedAt.CompareTo(right.UpdatedAt);
    }

    private static string BuildConflictFileName(string id, string side)
    {
        return $"{id}_{DateTime.Now:yyyyMMddHHmmssfff}_{side}.md";
    }

    private static void BackupIfExists(string source, string backup)
    {
        if (!File.Exists(source))
        {
            return;
        }

        var dir = Path.GetDirectoryName(backup);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        CopyWithRetry(source, backup, overwrite: true);
    }

    private static void CopyWithRetry(string source, string destination, bool overwrite)
    {
        var dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        Exception? lastError = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                File.Copy(source, destination, overwrite);
                return;
            }
            catch (IOException ex)
            {
                lastError = ex;
                Thread.Sleep(120 * attempt);
            }
            catch (UnauthorizedAccessException ex)
            {
                lastError = ex;
                Thread.Sleep(120 * attempt);
            }
        }

        throw new IOException($"文件复制失败: {source} -> {destination}", lastError);
    }

    private void EnsureGitInstalled(string token)
    {
        var result = RunProcess("git", "--version", null, token);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("未检测到 git，请先安装 Git。\n" + result.Error);
        }
    }

    private void EnsureRepositoryReady(string cacheDir, string remoteUrl, string remoteUrlWithToken, string token)
    {
        if (!Directory.Exists(Path.Combine(cacheDir, ".git")))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheDir) ?? _configService.ConfigDirectory);
            var cloneResult = RunProcess("git", $"clone \"{remoteUrlWithToken}\" \"{cacheDir}\"", null, token, timeoutMs: 120000);
            if (cloneResult.ExitCode != 0)
            {
                throw new InvalidOperationException("克隆仓库失败：" + cloneResult.Error);
            }

            RunProcess("git", $"remote set-url origin \"{remoteUrl}\"", cacheDir, token);
            return;
        }

        var setResult = RunProcess("git", $"remote set-url origin \"{remoteUrl}\"", cacheDir, token);
        if (setResult.ExitCode != 0)
        {
            throw new InvalidOperationException("设置远端地址失败：" + setResult.Error);
        }
    }

    private string DetermineSyncBranch(string cacheDir, string remoteUrlWithToken, string configuredBranch, string token)
    {
        var preferred = string.IsNullOrWhiteSpace(configuredBranch) ? string.Empty : configuredBranch.Trim();
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var hasPreferred = RunProcess("git", $"ls-remote --heads \"{remoteUrlWithToken}\" {preferred}", cacheDir, token);
            if (hasPreferred.ExitCode == 0 && !string.IsNullOrWhiteSpace(hasPreferred.Output))
            {
                return preferred;
            }
        }

        var symref = RunProcess("git", $"ls-remote --symref \"{remoteUrlWithToken}\" HEAD", cacheDir, token);
        if (symref.ExitCode == 0)
        {
            foreach (var line in symref.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("ref:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var parts = trimmed.Split('\t');
                if (parts.Length < 2)
                {
                    continue;
                }

                var refName = parts[0].Replace("ref:", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                if (refName.StartsWith("refs/heads/", StringComparison.OrdinalIgnoreCase))
                {
                    return refName[11..];
                }
            }
        }

        return string.IsNullOrWhiteSpace(preferred) ? "master" : preferred;
    }

    private void PullLatest(string cacheDir, string remoteUrlWithToken, string branch, string token)
    {
        RunProcess("git", $"fetch \"{remoteUrlWithToken}\" {branch}", cacheDir, token, timeoutMs: 120000);
        var checkout = RunProcess("git", $"checkout {branch}", cacheDir, token);
        if (checkout.ExitCode != 0)
        {
            RunProcess("git", $"checkout -b {branch}", cacheDir, token);
        }

        RunProcess("git", $"pull --rebase \"{remoteUrlWithToken}\" {branch}", cacheDir, token, timeoutMs: 120000);
    }

    private void CommitAndPush(string cacheDir, string remoteUrlWithToken, string branch, SyncStats stats, string token)
    {
        var hasChanges = RunProcess("git", "status --porcelain", cacheDir, token);
        if (hasChanges.ExitCode != 0)
        {
            throw new InvalidOperationException("检测仓库状态失败：" + hasChanges.Error);
        }

        if (string.IsNullOrWhiteSpace(hasChanges.Output))
        {
            return;
        }

        RunProcess("git", "config user.name \"FlashNote Sync\"", cacheDir, token);
        RunProcess("git", "config user.email \"flashnote-sync@local\"", cacheDir, token);

        var add = RunProcess("git", "add -A", cacheDir, token);
        if (add.ExitCode != 0)
        {
            throw new InvalidOperationException("添加提交文件失败：" + add.Error);
        }

        var message = $"sync: {DateTime.Now:yyyy-MM-dd HH:mm:ss} p{stats.Pushed}-l{stats.Pulled}-c{stats.Conflicts}";
        var commit = RunProcess("git", $"commit -m \"{message}\"", cacheDir, token);
        if (commit.ExitCode != 0 && !commit.Output.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("提交失败：" + commit.Error);
        }

        var push = RunProcess("git", $"push \"{remoteUrlWithToken}\" HEAD:{branch}", cacheDir, token, timeoutMs: 120000);
        if (push.ExitCode != 0)
        {
            throw new InvalidOperationException("推送失败：" + push.Error);
        }
    }

    private ProcessResult RunProcess(string fileName, string arguments, string? workDir, string tokenToMask, int timeoutMs = 60000)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = string.IsNullOrWhiteSpace(workDir) ? Environment.CurrentDirectory : workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();

        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return new ProcessResult(-1, string.Empty, "命令执行超时");
        }

        return new ProcessResult(
            process.ExitCode,
            SanitizeSensitive(output, tokenToMask),
            SanitizeSensitive(error, tokenToMask));
    }

    private static string SanitizeSensitive(string text, string token)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(token))
        {
            return text;
        }

        return text.Replace(token, "***", StringComparison.Ordinal);
    }

    private RepoIdentity ResolveRepoIdentity()
    {
        var configuredUrl = _configService.SyncRepositoryUrl;
        if (TryParseRepoUrl(configuredUrl, out var userFromUrl, out var repoFromUrl))
        {
            return new RepoIdentity(userFromUrl, repoFromUrl);
        }

        var userId = _authService.CurrentUserId;
        var repoName = string.IsNullOrWhiteSpace(_configService.SyncRepositoryName) ? "flash-note" : _configService.SyncRepositoryName;
        return new RepoIdentity(userId, repoName);
    }

    private static bool TryParseRepoUrl(string? url, out string userId, out string repoName)
    {
        userId = string.Empty;
        repoName = string.Empty;

        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var match = GiteeRepoRegex.Match(url.Trim());
        if (!match.Success)
        {
            return false;
        }

        userId = match.Groups["user"].Value;
        repoName = match.Groups["repo"].Value;
        return !string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(repoName);
    }

    private string GetCacheDirectory(string userId, string repoName)
    {
        var safe = SanitizePathSegment($"{userId}_{repoName}");
        return Path.Combine(_configService.ConfigDirectory, "sync-cache", safe);
    }

    private static string BuildRemoteUrl(string userId, string repoName, string? token, bool withToken)
    {
        if (!withToken)
        {
            return $"https://gitee.com/{userId}/{repoName}.git";
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("构建鉴权 URL 失败：缺少 Token。");
        }

        var escapedUser = Uri.EscapeDataString(userId);
        var escapedToken = Uri.EscapeDataString(token);
        return $"https://{escapedUser}:{escapedToken}@gitee.com/{userId}/{repoName}.git";
    }

    private static string SanitizePathSegment(string value)
    {
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            value = value.Replace(ch, '_');
        }

        return value;
    }

    private static string TrimBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "<empty>";
        }

        return body.Length <= 160 ? body : body[..160] + "...";
    }

    private sealed record NoteSnapshot(string Id, string FilePath, int Version, DateTime UpdatedAt, string ContentHash);
    private readonly record struct LibrarySyncStats(int Pushed, int Pulled, int Conflicts, int Skipped);
    private readonly record struct SyncStats(int Pushed, int Pulled, int Conflicts, int Skipped, List<string> Errors);
    private readonly record struct ProcessResult(int ExitCode, string Output, string Error);
    private readonly record struct RepoIdentity(string UserId, string RepoName);
}

public readonly record struct SyncResult(bool Success, string Message, string RemoteRoot)
{
    public static SyncResult Ok(string message, string remoteRoot) => new(true, message, remoteRoot);
    public static SyncResult Fail(string message, string remoteRoot) => new(false, message, remoteRoot);
}
