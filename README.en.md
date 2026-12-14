<p align="center">
  <a href="README.md">简体中文</a>　·　<a href="README.en.md"><b>English</b></a>
</p>

![FlashNote · Markdown sticky notes for Windows. Press Shift + Space to capture a thought.](docs/assets/flashnote-en.png)

<p align="center">
  <b>FlashNote keeps your sticky notes as local Markdown files on Windows.</b><br>
  Jot down an idea from any app, drag it onto your desktop, and find it later by tag or keyword.
</p>

<p align="center">
  <a href="https://github.com/fishermangw/FlashNote/releases/download/v1.1.0-rc.1/FlashNote-v1.1.0-rc.1-win-x64.zip"><b>Download for Windows x64</b></a>　·　<a href="https://github.com/fishermangw/FlashNote/releases/tag/v1.1.0-rc.1">Release notes</a>　·　<a href="#backup-and-privacy">Backup and privacy</a>　·　<a href="https://github.com/fishermangw/FlashNote/issues">Report an issue</a>
</p>

<p align="center">
  <a href="https://github.com/fishermangw/FlashNote/actions/workflows/checks.yml"><img alt="Windows build and tests" src="https://github.com/fishermangw/FlashNote/actions/workflows/checks.yml/badge.svg?branch=main"></a>
</p>

> [!NOTE]
> **v1.1.0-rc.1** is an unsigned release candidate for Windows x64. The app interface and time parser currently use Chinese. Extract the entire ZIP to a new folder and run `FlashNote.exe`. The .NET 10 desktop runtime is included. [Download the SHA-256 checksum](https://github.com/fishermangw/FlashNote/releases/download/v1.1.0-rc.1/FlashNote-v1.1.0-rc.1-win-x64.zip.sha256)

## From a quick note to a reminder

Press <kbd>Shift</kbd> + <kbd>Space</kbd> to open quick entry. You can write notes in English. To try time recognition, enable reminders in **Settings → General** (设置 → 常规 → 启用到期提醒) and start with the Chinese phrase for “tomorrow at 3 PM”.

```text
明天下午三点 Review the demo with the team #design
```

1. **Save it.** Check the time preview, then press <kbd>Enter</kbd>. Use <kbd>Shift</kbd> + <kbd>Enter</kbd> for a new line or <kbd>Esc</kbd> to hide the draft.
2. **Keep it in view.** Click the floating dock, then drag the note from the manager to the desktop. Paste an image, collapse the note, or adjust its opacity.
3. **Follow up.** Reminders show a count without revealing note text. Snooze for ten minutes if needed. Keep FlashNote running with the relevant library open.
4. **Find it later.** In the manager, press <kbd>Ctrl</kbd> + <kbd>F</kbd> and search for `#design demo`. Archived notes remain available under All notes (所有笔记).

## Everyday controls

| Task | How to do it |
| --- | --- |
| Separate work and personal notes | Create local libraries with their own notes, images, tags, and quick-entry drafts. |
| Hide notes for a meeting | Right-click the dock to hide all sticky notes. Use the same menu to bring them back. |
| Undo a deletion or edit | Double-click an item in the recycle bin (回收站), or right-click a note and choose version history (历史版本) to review up to 20 previous versions. |
| Move to another computer | Export a ZIP under Libraries and backup (笔记库与备份). Restoring creates a separate folder and leaves existing libraries intact. |

## Backup and privacy

Local use requires no account. The default library is in the `FlashNote` folder under Documents. Before upgrading, exit the old app and back up the entire library, including hidden folders, and `%APPDATA%\FlashNote`. To reopen an existing library, choose 打开已有库 and select the directory containing `Notes`.

Windows DPAPI protects the access token and unsent quick-entry drafts for the current Windows user. **Markdown files, images and ZIP backups are unencrypted.** A ZIP includes notes, recycled items, linked folder paths, supported images and tags. Version history, conflicts and account data stay outside the ZIP. Optional daily backups cover the last seven calendar days. Keep a separate copy on another drive.

### Optional Gitee sync

Sync is experimental and off by default. Try a test library first. Install Git for Windows, verify your Gitee account under 账户, and select a dedicated private repository and its branch under 云同步. Review the libraries you authorize. Manual sync covers all authorized libraries. Automatic sync has a separate switch.

Use 从云端恢复 to select the original library on another computer. Choose 解决冲突 to compare conflicting versions and sync again after resolving them. Library names, note text, recycled items, referenced images, tags and custom fields can remain in Git history. Sync does not provide end-to-end encryption.

## Build and test

Install the .NET 10 SDK and Git. Run these commands from the repository root.

```sh
dotnet restore FlashNote.csproj -r win-x64 --locked-mode
dotnet build FlashNote.csproj -r win-x64 -c Release --no-restore --no-self-contained
dotnet run --project tests/FlashNote.Checks.csproj -c Release
```

Append `-- --scale` to the last command to test 1,000 and 10,000 synthetic notes. To check WPF resources and window templates on Windows, run `dotnet run --project tests/WindowsSmoke/WindowsSmoke.csproj -r win-x64 -c Release`.

[Build checks](https://github.com/fishermangw/FlashNote/actions/workflows/checks.yml) · [All releases](https://github.com/fishermangw/FlashNote/releases) · [中文指南](docs/guide.zh-CN.md)
