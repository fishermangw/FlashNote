using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FlashNote.Services;

/// <summary>每轮同步使用独立的临时仓库。远端分支必须已存在，推送不可强制覆盖。</summary>
internal sealed class SyncGit
{
    private readonly string _directory;
    private readonly string _remote;
    private readonly string _branchRef;
    private readonly string? _authorization;

    internal SyncGit(string cacheDir, string remoteUrl, string branch, string userId, string token)
    {
        _directory = Path.GetFullPath(cacheDir);
        _remote = remoteUrl;
        if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') || branch.Any(char.IsControl))
            throw new ArgumentException("同步分支名无效。");
        _branchRef = "refs/heads/" + branch;

        // 本地仓库用于离线验证，绝不向本地进程传递账户凭据。
        if (token.Length == 0 && Path.IsPathFullyQualified(remoteUrl) &&
            !remoteUrl.StartsWith(@"\\") && !remoteUrl.StartsWith("//"))
            return;

        if (!Regex.IsMatch(remoteUrl, @"\Ahttps://gitee\.com/[A-Za-z0-9_-]+/[A-Za-z0-9_-][A-Za-z0-9_.-]*\.git\z") ||
            string.IsNullOrWhiteSpace(token) || !Regex.IsMatch(userId, @"\A[A-Za-z0-9_-]+\z"))
            throw new ArgumentException("Gitee 仓库或账号信息无效。");

        _authorization = "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(userId + ":" + token));
    }

    internal async Task PrepareAsync()
    {
        Directory.CreateDirectory(_directory);
        if (Directory.EnumerateFileSystemEntries(_directory).Any() ||
            (File.GetAttributes(_directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("同步临时目录必须为空且不能是链接。");

        await GitAsync("init", "--quiet", "--template=");
        await GitAsync("check-ref-format", _branchRef);
        await GitAsync("fetch", "--quiet", "--no-tags", "--depth=1", "--no-recurse-submodules", "--", _remote, _branchRef);

        // 检出前检查树，避免在磁盘上创建远端链接或进入嵌套仓库。
        var tree = await GitAsync("ls-tree", "-r", "-z", "FETCH_HEAD");
        var paths = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in tree.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!entry.StartsWith("100644 blob ", StringComparison.Ordinal) &&
                !entry.StartsWith("100755 blob ", StringComparison.Ordinal))
                throw new InvalidDataException("同步仓库中含有链接或子模块，已停止同步。");
            var path = entry[(entry.IndexOf('\t') + 1)..];
            if (!paths.Add(path) || path.Split('/').Any(name => !LibraryIO.IsSafeName(name) ||
                name.Equals(".git", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("远端文件名无效或重复，已停止同步。");
        }

        // Git 本地属性优先级最高，确保远端 .gitattributes 不会改写笔记或附件。
        var info = Directory.CreateDirectory(Path.Combine(_directory, ".git", "info"));
        File.WriteAllText(Path.Combine(info.FullName, "attributes"),
            "* -text -crlf -filter -ident !working-tree-encoding !eol\n");
        await GitAsync("checkout", "--quiet", "--detach", "FETCH_HEAD");
    }

    internal async Task PublishAsync(string relativeRoot, Action? checkAccess = null)
    {
        var root = relativeRoot.Replace('\\', '/');
        if (root.Split('/').Any(part => !Regex.IsMatch(part, @"\A[A-Za-z0-9_-][A-Za-z0-9_.-]*\z")))
            throw new ArgumentException("同步目录无效。");

        await GitAsync("add", "-f", "-A", "--", root);
        if ((await GitAsync("diff", "--cached", "--name-only", "-z", "--", root)).Length != 0)
        {
            await GitAsync("commit", "--quiet", "-m", "FlashNote sync");
            checkAccess?.Invoke();
            await GitAsync("push", "--quiet", "--", _remote, "HEAD:" + _branchRef);
        }

        // 没有待提交文件也可能是远端在同步过程中发生了变化。
        var local = (await GitAsync("rev-parse", "--verify", "HEAD")).Trim();
        var published = (await GitAsync("ls-remote", "--exit-code", "--refs", "--", _remote, _branchRef)).Trim();
        if (!string.Equals(published, local + "\t" + _branchRef, StringComparison.Ordinal))
            throw new InvalidOperationException("远端分支已变化，请重新同步。");
    }

    private async Task<string> GitAsync(string command, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = _directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_directory, ".git", "no-global-config");
        start.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_LITERAL_PATHSPECS"] = "1";
        start.Environment["GIT_ALLOW_PROTOCOL"] = _authorization == null ? "file" : "https";

        if (_authorization != null && command is "fetch" or "push" or "ls-remote")
        {
            start.Environment["GIT_CONFIG_COUNT"] = "1";
            start.Environment["GIT_CONFIG_KEY_0"] = "http.https://gitee.com/.extraheader";
            start.Environment["GIT_CONFIG_VALUE_0"] = _authorization;
        }
        foreach (var config in new[]
        {
            "fetch.fsckObjects=true", "credential.helper=", "http.followRedirects=false", "core.hooksPath=.git/no-hooks",
            "core.protectNTFS=true", "core.protectHFS=true", "core.autocrlf=false",
            "user.name=FlashNote Sync", "user.email=flashnote-sync@localhost"
        })
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(config);
        }
        start.ArgumentList.Add(command);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new InvalidOperationException("无法启动 Git，请确认 Git 已安装并已加入 PATH。");
        }

        // 同时排空两个管道，超时覆盖进程和所有输出。不要把 Git 的原始输出写入日志或错误信息。
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(), output, errors).WaitAsync(TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            throw new TimeoutException($"Git {command} 超时，请稍后重试。");
        }

        if (process.ExitCode != 0 && command == "fetch")
            throw new InvalidOperationException("拉取失败，请检查网络、Git 读取权限和分支名称（通常为 main 或 master）。不会自动切换分支。");
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Git {command} 失败（代码 {process.ExitCode}），请检查网络、分支和仓库权限。");
        return await output;
    }
}
