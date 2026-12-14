using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using FlashNote.Models;
using FlashNote.Services;
using Microsoft.Win32;

namespace FlashNote;

public partial class App
{
    internal async Task ManageLibraryAsync(string action, Window owner)
    {
        if (_libraryManager?.CurrentLibrary is not { } library || owner is not SettingsWindow settings ||
            _configService == null || _syncService == null) return;

        try
        {
            switch (action)
            {
                case "export":
                    var save = new SaveFileDialog
                    {
                        Title = "导出当前笔记库（包含回收站及本地路径，ZIP 未加密）",
                        FileName = $"FlashNote-{DateTime.Now:yyyyMMdd-HHmm}.zip",
                        Filter = "ZIP 备份|*.zip", AddExtension = true, OverwritePrompt = true
                    };
                    if (save.ShowDialog(owner) != true) return;
                    if (!await PrepareSwitchAsync()) return;
                    await WithFilesAsync(() => BackupService.Export(library.Path, save.FileName));
                    settings.ShowStatus("已导出当前库。请妥善保管未加密的 ZIP 备份。");
                    return;
                case "conflicts":
                    var conflicts = await _syncService.GetConflictsAsync(library);
                    if (conflicts.Count == 0) { settings.ShowStatus("当前库没有待处理的同步冲突。"); return; }
                    var choices = conflicts.Select(c => new ReviewItem(c.FileName, "", c.LocalFile, c.RemoteFile)).ToArray();
                    var comparison = new ReviewWindow(owner, "解决同步冲突", "请选择要保留的版本。另一个版本将备份到本地，请在处理后重新同步。",
                        choices, "保留本地", "采用云端", "本地");
                    if (comparison.ShowDialog() != true) return;
                    await _syncService.ResolveConflictAsync(library, conflicts[comparison.Index], comparison.UseOther);
                    settings.ShowStatus("已处理该项。请再次同步以确认结果。");
                    return;
                case "cloud":
                    var cloud = (await _syncService.ListCloudLibrariesAsync())
                        .Where(c => !_configService.Libraries.Any(l => string.Equals(c.Id, l.Id, StringComparison.OrdinalIgnoreCase)))
                        .ToArray();
                    if (cloud.Length == 0) { settings.ShowStatus("没有可添加的云端库，已关联的库可直接同步。"); return; }
                    var items = cloud.Select(c => new ReviewItem(c.Name, $"库编号 {c.Id}\n\n将在选定位置新建独立目录，不合并同名库。")).ToArray();
                    var picker = new ReviewWindow(owner, "从云端恢复笔记库",
                        "确认后会授权此库，并同步所有已授权库。请选择要下载的笔记库。", items, "授权并选择位置");
                    if (picker.ShowDialog() != true || !await PrepareSwitchAsync()) return;
                    var parent = PickFolder(owner, "选择新库的存放位置");
                    if (parent == null) return;
                    var selected = cloud[picker.Index];
                    var path = Path.Combine(parent, $"FlashNote-{Guid.NewGuid():N}");
                    var linked = _libraryManager.CreateLibrary(UniqueName(selected.Name), path, selected.Id);
                    _libraryManager.SwitchLibrary(linked.Id);
                    var result = await _syncService.ManualSyncAsync();
                    settings.ShowStatus(result.Success ? "已关联并同步云端库。" : "已关联，请稍后重试同步。" + result.Message, result.Success);
                    return;
                case "restore":
                    var open = new OpenFileDialog { Title = "选择 FlashNote 备份", Filter = "ZIP 备份|*.zip" };
                    if (open.ShowDialog(owner) != true) return;
                    var folder = PickFolder(owner, "选择恢复位置，将在其中创建新目录");
                    if (folder == null || !await PrepareSwitchAsync()) return;
                    var name = UniqueName($"恢复-{DateTime.Now:yyyyMMdd-HHmmss}");
                    var target = Path.Combine(folder, name);
                    await WithFilesAsync(() => BackupService.Restore(open.FileName, target));
                    var recovered = _libraryManager.OpenLibrary(name, target);
                    _libraryManager.SwitchLibrary(recovered.Id);
                    settings.ShowStatus("恢复完成，已切换到独立的本地库。");
                    return;
                case "open":
                    var directory = PickFolder(owner, "打开已有笔记库（包含 Notes 的目录）");
                    if (directory == null || !await PrepareSwitchAsync()) return;
                    var existing = _libraryManager.OpenLibrary(UniqueName(Path.GetFileName(directory)), directory);
                    _libraryManager.SwitchLibrary(existing.Id);
                    settings.ShowStatus("已打开本地库，未自动授权同步。");
                    return;
            }
        }
        catch (InvalidOperationException e) { settings.ShowStatus(e.Message, false); }
        catch (InvalidDataException) { settings.ShowStatus("不是有效的 FlashNote 备份或库标识，请检查文件。", false); }
        catch (Exception) { settings.ShowStatus("无法处理笔记库，请检查路径、磁盘空间、文件格式或读写权限。", false); }
        finally { _managerWindow?.RefreshLibrariesList(); }
    }

    private static string? PickFolder(Window owner, string title)
    {
        var picker = new OpenFolderDialog { Title = title };
        return picker.ShowDialog(owner) == true ? picker.FolderName : null;
    }

    private string UniqueName(string original)
    {
        var display = original;
        for (var n = 2; _configService!.Libraries.Any(l => string.Equals(l.Name, display, StringComparison.OrdinalIgnoreCase)); n++)
            display = $"{original} ({n})";
        return display;
    }
}
