using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FlashNote.Services;

public static class ImageService
{
    internal const int MaxPreviewLength = 256 * 1024;
    private const string RelativePrefix = "../images/";
    private const long MaxFileSize = 20 * 1024 * 1024;
    private static string _libraryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlashNote");

    public static void SetImageFolder(string libraryPath)
    {
        _libraryPath = libraryPath;
    }

    // 只接受当前库 images 目录中的普通文件。先限制路径形式，再访问文件系统。
    public static string? GetFullPath(string? fileName) => GetFullPath(fileName, _libraryPath);

    public static string? GetFullPath(string? fileName, string libraryPath)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        if (fileName.StartsWith(RelativePrefix, StringComparison.Ordinal))
            fileName = fileName[RelativePrefix.Length..];

        if (!LibraryIO.IsSafeName(fileName) || fileName.Length > 240 || fileName[0] == '.' ||
            fileName.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' or '.')) ||
            Path.GetExtension(fileName).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif"))
            return null;

        try
        {
            var folder = LocalImageFolder(libraryPath, create: false);
            if (folder == null) return null;
            var file = new FileInfo(Path.Combine(folder, fileName));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                file.Length is <= 0 or > MaxFileSize) return null;
            return file.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? LocalImageFolder(string libraryPath, bool create)
    {
        if (!Path.IsPathFullyQualified(libraryPath)) return null;
        if (OperatingSystem.IsWindows() &&
            (libraryPath.Length < 3 || !char.IsAsciiLetter(libraryPath[0]) || libraryPath[1] != ':'))
            return null;
        var library = new DirectoryInfo(libraryPath);
        if (new DriveInfo(library.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))
            return null;
        var folder = new DirectoryInfo(Path.Combine(library.FullName, "images"));
        if (LibraryIO.IsLink(folder.FullName) || !library.Exists) return null;
        if (create && !folder.Exists) folder.Create();
        folder.Refresh();
        return folder.Exists && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint) ? folder.FullName : null;
    }

    internal static readonly MarkdownPipeline PreviewPipeline = new MarkdownPipelineBuilder()
        .DisableHtml().UseSoftlineBreakAsHardlineBreak().Build();

    internal static string FirstLocalImage(string text, string libraryPath)
    {
        if (!text.Contains("![", StringComparison.Ordinal) || text.Length > MaxPreviewLength)
            return string.Empty;
        try
        {
            var document = Markdown.Parse(text, PreviewPipeline);
            foreach (var link in document.Descendants<LinkInline>())
            {
                if (link.IsImage && GetFullPath(link.Url, libraryPath) is string path)
                    return Path.GetFileName(path);
            }
        }
        catch (Exception)
        {
            // 封面解析失败不能阻止保存原文。
        }
        return string.Empty;
    }

    public static bool TryPasteImage(Window owner, System.Windows.Controls.TextBox editor, string? libraryPath = null)
    {
        try
        {
            if (!Clipboard.ContainsImage()) return false;
            var source = Clipboard.GetImage();
            if (source == null || (long)source.PixelWidth * source.PixelHeight > 32_000_000)
                throw new InvalidDataException();

            var folder = LocalImageFolder(libraryPath ?? _libraryPath, create: true);
            if (folder == null) throw new InvalidDataException();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            if (buffer.Length > MaxFileSize) throw new InvalidDataException();

            string name = $"{Guid.NewGuid():N}.png";
            using (var output = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write))
                buffer.WriteTo(output);

            var position = editor.SelectionStart;
            var text = $"![image]({RelativePrefix}{name})";
            editor.SelectedText = text;
            editor.Select(position + text.Length, 0);
        }
        catch (Exception)
        {
            MessageBox.Show(owner, "无法粘贴图片。请检查剪贴板、本地笔记库权限及图片大小（最多 3200 万像素、20 MB）。",
                "粘贴图片", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        return true;
    }
}
