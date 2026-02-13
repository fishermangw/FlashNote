using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace FlashNote.Services;

public static class ImageService
{
    private static string _imageFolder;
    public static string ImageFolder => _imageFolder;


    static ImageService()
    {
        // 默认路径（兼容旧代码）
        _imageFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlashNote", "Images");
        if (!Directory.Exists(_imageFolder)) Directory.CreateDirectory(_imageFolder);
    }

    /// <summary>
    /// 设置当前笔记库的images文件夹路径
    /// </summary>
    public static void SetImageFolder(string libraryPath)
    {
        _imageFolder = Path.Combine(libraryPath, "images");
        if (!Directory.Exists(_imageFolder)) Directory.CreateDirectory(_imageFolder);
    }

    public static string SaveImageFromClipboard()
    {
        // 显式引用 System.Windows.Clipboard 防止歧义
        if (!System.Windows.Clipboard.ContainsImage()) return string.Empty;

        try
        {
            var imageSource = System.Windows.Clipboard.GetImage();
            if (imageSource == null) return string.Empty;

            // 生成唯一文件名
            string fileName = $"{Guid.NewGuid()}.jpg";
            string filePath = Path.Combine(_imageFolder, fileName);

            // 压缩并保存 (JPEG 格式，质量 80)
            using (var fileStream = new FileStream(filePath, FileMode.Create))
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
                encoder.Frames.Add(BitmapFrame.Create(imageSource));
                encoder.Save(fileStream);
            }

            return fileName;
        }
        catch
        {
            return string.Empty;
        }
    }

    // 修改返回类型为 string? 以匹配 null 返回值，消除警告
    public static string? GetFullPath(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        return Path.Combine(_imageFolder, fileName);
    }
}
