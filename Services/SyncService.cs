using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FlashNote.Models;

namespace FlashNote.Services;

public class SyncService
{
    private readonly ConfigService _config;
    private readonly AuthService _auth;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private static readonly HttpClient Api = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://gitee.com/api/v5/"),
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 1024 * 1024
    };

    public event Action? LocalFilesChanged;

    public SyncService(ConfigService configService, AuthService authService)
    {
        _config = configService;
        _auth = authService;
    }

    public static bool ValidateSettings(string userId, string repositoryUrl, string repositoryName,
        string branch, out string error)
    {
        try
        {
            Target.Parse(userId, repositoryUrl, repositoryName, branch);
            error = string.Empty;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private sealed record Target(string User, string Repo, string Branch)
    {
        internal string Url => $"https://gitee.com/{User}/{Repo}.git";
        internal string Root => $"users/{User}/libraries";
        internal static Target Parse(string user, string url, string repo, string branch)
        {
            if (!IsUser(user)) throw new InvalidOperationException("请先登录 Gitee 账号。");
            if (!string.IsNullOrEmpty(repo) && !ValidRepo(repo))
                throw new InvalidOperationException("仓库名无效，请只填写仓库名，不要包含路径或 .git。");
            if (!string.IsNullOrWhiteSpace(url))
            {
                var match = Regex.Match(url.Trim(), @"\Ahttps://gitee\.com/([a-zA-Z0-9_-]+)/([a-zA-Z0-9_.-]+?)(?:\.git)?/?\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!match.Success || !match.Groups[1].Value.Equals(user, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请填写当前账户的 Gitee HTTPS 仓库地址，或留空使用仓库名。");
                repo = match.Groups[2].Value;
            }
            if (!ValidRepo(repo))
                throw new InvalidOperationException("仓库名无效，请只填写仓库名，不要包含路径或 .git。");
            if (branch.Length is 0 or > 200 || branch.Contains("..") || branch == "HEAD" ||
                branch.Split('/').Any(part => !Regex.IsMatch(part, @"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z") ||
                    part.EndsWith('.') || part.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("同步分支名无效，请检查分支名称。");
            return new Target(user, repo, branch);
        }

        private static bool ValidRepo(string repo) =>
            Regex.IsMatch(repo, @"\A[a-zA-Z0-9_-][a-zA-Z0-9_.-]{0,99}\z") &&
            !repo.Contains("..") && !repo.EndsWith('.') && !repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase);
    }

    private Target Current => Target.Parse(_auth.CurrentUserId, _config.SyncRepositoryUrl,
        _config.SyncRepositoryName, _config.SyncBranch);

    public string GetRemoteRootPreview()
    {
        try { return Current.Url + " · " + Current.Branch; }
        catch (InvalidOperationException ex) { return ex.Message; }
    }

    private static bool IsUser(string user) => Regex.IsMatch(user, @"\A[A-Za-z0-9_-]{3,64}\z") &&
        LibraryIO.IsSafeName(user);

    // 用户名必须与令牌的实际所有者一致。禁止凭据出现在查询串、Git 地址或诊断消息中。
    public static async Task<bool> VerifyAccountAsync(string userId, string token)
    {
        if (!IsUser(userId) || string.IsNullOrWhiteSpace(token) || token.Any(char.IsControl)) return false;
        using var response = await SendAsync("user", token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return false;
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Gitee 账号验证暂时不可用。");
        var info = await ReadResponseAsync(response);
        return Matches(info, "login", userId);
    }

    private static bool Matches(JsonElement obj, string property, string expected) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String && expected.Equals(value.GetString(), StringComparison.OrdinalIgnoreCase);

    private sealed class TransientFailure() : InvalidOperationException("Gitee 暂时无法连接，请稍后重试。");

    private static async Task<HttpResponseMessage> SendAsync(string path, string token, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post, path);
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("token", token);
            request.Content = content;
            var response = await Api.SendAsync(request);
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            {
                response.Dispose();
                throw new TransientFailure();
            }
            return response;
        }
        catch (TaskCanceledException) { throw new TransientFailure(); }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.ConnectionError or
            HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded)
        {
            throw new TransientFailure();
        }
        catch (Exception ex) when (ex is HttpRequestException or FormatException)
        {
            throw new InvalidOperationException("Gitee 连接失败，请检查网络和账户授权后重试。");
        }
    }

    private static async Task<JsonElement> ReadResponseAsync(HttpResponseMessage response)
    {
        try { return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync()); }
        catch (JsonException) { throw new InvalidOperationException("Gitee 返回的数据格式异常，已停止同步。"); }
    }

    private static async Task CheckRepositoryAsync(Target target, string token, bool allowCreate)
    {
        if (!await VerifyAccountAsync(target.User, token))
            throw new InvalidOperationException("Gitee 身份验证失败，请重新登录。");

        var path = $"repos/{target.User}/{target.Repo}";
        var response = await SendAsync(path, token);
        if (response.StatusCode == HttpStatusCode.NotFound && allowCreate)
        {
            response.Dispose();
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["name"] = target.Repo, ["private"] = "true", ["auto_init"] = "true"
            });
            response = await SendAsync("user/repos", token, form);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("无法访问指定的 Gitee 私有仓库，请检查仓库名称及权限。");
            var repo = await ReadResponseAsync(response);
            if (!IsPrivateRepository(repo, target.User, target.Repo))
                throw new InvalidOperationException("无法确认目标为本人私有仓库，已停止同步。");
        }
    }

    internal static bool IsPrivateRepository(JsonElement repo, string user, string name) =>
        Matches(repo, "path", name) && repo.TryGetProperty("owner", out var owner) &&
        Matches(owner, "login", user) && repo.TryGetProperty("private", out var isPrivate) &&
        isPrivate.ValueKind == JsonValueKind.True;

    public async Task<SyncResult> ManualSyncAsync()
    {
        try
        {
            var libraries = _config.Libraries.Where(l => l.SyncEnabled).Select(l =>
                new LibraryInfo { Id = l.Id, Name = l.Name, Path = l.Path, SyncEnabled = true }).ToArray();
            if (libraries.Length == 0)
                return SyncResult.Fail("尚未选择笔记库，请先在设置中授权需要同步的库。", string.Empty);
            void EnsureSelected()
            {
                if (libraries.Any(lib => !_config.Libraries.Any(l => l.SyncEnabled && l.Id == lib.Id &&
                        l.Path == lib.Path && l.Name == lib.Name)))
                    throw new InvalidOperationException("笔记库同步授权已变化，请重新确认后同步。");
            }

            return await WithRepositoryAsync(true, async (target, repo, path, checkAccess) =>
            {
                var batch = new SyncFiles(_config.ConfigDirectory, target.Url, target.Branch);
                try
                {
                    await WithFilesAsync(() => batch.Merge(libraries, path));
                }
                finally
                {
                    // 即便推送失败，也要让已经写入磁盘的远端修改立即可见。
                    if (batch.LocalChanged) LocalFilesChanged?.Invoke();
                }
                checkAccess();
                await repo.PublishAsync(target.Root, checkAccess);
                // 只有远端已确认，才可推进基准。重试总是从最新快照重算未推送的更改。
                await WithFilesAsync(batch.SaveState);
                return new SyncResult(batch.Conflicts == 0 && batch.Missing == 0, batch.Summary, target.Url);
            }, EnsureSelected);
        }
        catch (Exception ex)
        {
            return SyncResult.Fail(SafeMessage(ex), string.Empty);
        }
    }

    public async Task<IReadOnlyList<CloudLibrary>> ListCloudLibrariesAsync()
    {
        try
        {
            return await WithRepositoryAsync(false, (_, _, path, _) => Task.Run(() => SyncFiles.ListLibraries(path)));
        }
        catch (Exception ex) { throw new InvalidOperationException(SafeMessage(ex)); }
    }

    private async Task<T> WithRepositoryAsync<T>(bool write,
        Func<Target, SyncGit, string, Action, Task<T>> action, Action? ensureSelected = null)
    {
        var target = Current;
        await _syncGate.WaitAsync();
        try
        {
            EnsureCurrent(target);
            var token = _auth.ReadToken();
            if (string.IsNullOrWhiteSpace(token) || target.Url.Contains(token, StringComparison.Ordinal) ||
                target.Branch.Contains(token, StringComparison.Ordinal))
                throw new InvalidOperationException("账户或仓库信息无效，请仅在令牌框中输入令牌。");
            for (int attempt = 0; ; attempt++)
            {
                CheckAccess();
                try
                {
                    await CheckRepositoryAsync(target, token, write);
                    CheckAccess();
                    var temp = Directory.CreateTempSubdirectory("FlashNote-");
                    try
                    {
                        var repo = new SyncGit(temp.FullName, target.Url, target.Branch, target.User, token);
                        await repo.PrepareAsync();
                        CheckAccess();
                        return await action(target, repo, Path.Combine(temp.FullName, target.Root), CheckAccess);
                    }
                    finally
                    {
                        try { await Task.Run(() => DeleteWorkspace(temp)); }
                        catch (IOException) { /* A locked temp file must not mask a failed push. */ }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                catch (Exception ex) when (attempt == 0 && ex is TransientFailure or TimeoutException)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }

            void CheckAccess()
            {
                EnsureCurrent(target);
                ensureSelected?.Invoke();
                if (_auth.ReadToken() != token)
                    throw new InvalidOperationException("账户凭据已更新，请重新同步。");
            }
        }
        finally { _syncGate.Release(); }
    }

    private static void DeleteWorkspace(DirectoryInfo directory)
    {
        if (!directory.Exists || LibraryIO.IsLink(directory.FullName)) return;
        foreach (var file in directory.EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }))
            if (file.IsReadOnly) file.IsReadOnly = false;
        directory.Delete(true);
    }

    private void EnsureCurrent(Target target)
    {
        if (!_config.SyncEnabled) throw new InvalidOperationException("同步未启用，请先在设置中开启。");
        if (!_auth.IsLoggedIn || Current != target)
            throw new InvalidOperationException("同步配置或登录状态已变化，请重新确认后同步。");
    }

    private static string SafeMessage(Exception ex) => ex switch
    {
        InvalidOperationException or TimeoutException => ex.Message,
        UnauthorizedAccessException => "无法访问同步文件，请检查目录权限。",
        IOException or InvalidDataException or JsonException => "同步文件无法读取或格式异常，请检查笔记库、链接及磁盘空间。",
        _ => "同步未完成，请检查网络、分支和笔记库后重试。"
    };

    private static async Task WithFilesAsync(Action action)
    {
        await LibraryIO.Gate.WaitAsync();
        try { await Task.Run(action); }
        finally { LibraryIO.Gate.Release(); }
    }

    public async Task<IReadOnlyList<SyncConflict>> GetConflictsAsync(LibraryInfo library)
    {
        IReadOnlyList<SyncConflict> items = Array.Empty<SyncConflict>();
        await WithConflictStateAsync(library, state => items = state.ListConflicts(library));
        return items;
    }

    public async Task ResolveConflictAsync(LibraryInfo library, SyncConflict conflict, bool keepRemote)
    {
        await WithConflictStateAsync(library, state => state.Resolve(library, conflict, keepRemote));
        if (keepRemote) LocalFilesChanged?.Invoke();
    }

    private async Task WithConflictStateAsync(LibraryInfo library, Action<SyncFiles> action)
    {
        await _syncGate.WaitAsync();
        try
        {
            var target = Current;
            var state = new SyncFiles(_config.ConfigDirectory, target.Url, target.Branch);
            if (!_config.Libraries.Any(l => l.Id == library.Id && l.Path == library.Path))
                throw new InvalidOperationException("笔记库已切换，请重新打开。");
            await WithFilesAsync(() => action(state));
        }
        catch (Exception ex) { throw new InvalidOperationException(SafeMessage(ex)); }
        finally { _syncGate.Release(); }
    }
}

public sealed record CloudLibrary(string Id, string Name);
public sealed record SyncConflict(string FileName, string LocalFile, string RemoteFile, string LocalHash, string RemoteHash);

public readonly record struct SyncResult(bool Success, string Message, string RemoteRoot)
{
    public static SyncResult Ok(string message, string remoteRoot) => new(true, message, remoteRoot);
    public static SyncResult Fail(string message, string remoteRoot) => new(false, message, remoteRoot);
}
