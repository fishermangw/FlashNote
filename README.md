<p align="center">
  <a href="README.md"><b>简体中文</b></a>　·　<a href="README.en.md">English</a>
</p>

![FlashNote · 随手记，贴桌面，到点提醒。按 Shift + 空格快速输入。](docs/assets/flashnote.png)

<p align="center">
  <b>FlashNote 是一款 Windows 桌面便签，笔记以 Markdown 文件保存在本机。</b><br>
  Capture ideas, pin notes to your Windows desktop, and keep your Markdown files on your own computer.
</p>

<p align="center">
  <a href="https://github.com/fishermangw/FlashNote/releases/download/v1.1.0-rc.1/FlashNote-v1.1.0-rc.1-win-x64.zip"><b>下载 Windows x64</b></a>　·　<a href="https://github.com/fishermangw/FlashNote/releases/tag/v1.1.0-rc.1">版本说明</a>　·　<a href="docs/guide.zh-CN.md">使用与升级指南</a>　·　<a href="https://github.com/fishermangw/FlashNote/issues">反馈问题</a>
</p>

<p align="center">
  <a href="https://github.com/fishermangw/FlashNote/actions/workflows/checks.yml"><img alt="Windows 构建与测试" src="https://github.com/fishermangw/FlashNote/actions/workflows/checks.yml/badge.svg?branch=main"></a>
</p>

> [!NOTE]
> **v1.1.0-rc.1 候选版** · Windows x64 · 中文界面 · 未签名。完整解压后运行 `FlashNote.exe`，已包含 .NET 10 桌面运行时。升级前请先退出旧版并备份笔记库。[校验 SHA-256](https://github.com/fishermangw/FlashNote/releases/download/v1.1.0-rc.1/FlashNote-v1.1.0-rc.1-win-x64.zip.sha256)

## 从一句话到一条提醒

在 **设置 → 常规** 打开「启用到期提醒」，按 <kbd>Shift</kbd> + <kbd>空格</kbd>，试着写下这句话。

```text
明天下午三点和团队过一遍演示稿 #设计评审
```

1. **记下来**　核对预览里的日期和时间，按 <kbd>Enter</kbd> 保存。想多写几行，按 <kbd>Shift</kbd> + <kbd>Enter</kbd>。
2. **贴到桌面**　点悬浮球打开管理器，把这条笔记拖出来。准备演示时可以贴图、折叠便签，或调整透明度。
3. **准时跟进**　到点只显示待办数量，忙时可延后 10 分钟。提醒需要程序运行并打开对应的库。
4. **找回记录**　按 <kbd>Ctrl</kbd> + <kbd>F</kbd> 搜索 `#设计评审 演示稿`。完成后归档，日后仍能在「所有笔记」里查到。

## 你的笔记在哪里？

| 你想做的事 | 在 FlashNote 中操作 |
| --- | --- |
| 分开工作和生活 | 创建多个本地笔记库。每个库有独立的笔记、图片、标签和快记草稿。 |
| 开会时暂时收起便签 | 右键悬浮球，选择「隐藏所有悬浮便签」。会后可一次恢复。 |
| 找回删掉或改错的内容 | 在回收站双击恢复笔记，或右键选择「历史版本」查看最近 20 个版本。 |
| 换电脑或恢复备份 | 在「笔记库与备份」中导出 ZIP。恢复时会新建独立目录，保留现有库。 |
| 在两台设备间同步 | 按库授权 Gitee 私有仓库，支持引用图片、标签、云端选库和冲突对比。[查看同步说明](docs/guide.zh-CN.md#云同步测试) |

## 隐私与备份

本地使用无需登录。默认库位于「文档」下的 `FlashNote` 文件夹。令牌和未提交的快记草稿由当前 Windows 用户的 DPAPI 保护。**本地 Markdown、图片和 ZIP 备份均为明文**，请把备份放在可信的位置。

云同步默认关闭，仍在测试。授权后，库名、正文、回收站、引用图片、标签及自定义字段可能保留在 Git 历史中。建议先用单独的测试库体验。移到回收站会保留正文。

## 从源码构建

安装 .NET 10 SDK 和 Git，在仓库根目录运行以下命令。

```sh
dotnet restore FlashNote.csproj -r win-x64 --locked-mode
dotnet build FlashNote.csproj -r win-x64 -c Release --no-restore --no-self-contained
dotnet run --project tests/FlashNote.Checks.csproj -c Release
```

[Windows 窗口检查与打包](docs/guide.zh-CN.md#构建与验证) · [升级验收清单](docs/P0-升级执行清单.md) · [查看所有版本](https://github.com/fishermangw/FlashNote/releases)
