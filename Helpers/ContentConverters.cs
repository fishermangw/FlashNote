using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;

namespace FlashNote.Helpers;

// 1. 提取正文 (去除开头的 #标签)
public class NoteBodyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string content && !string.IsNullOrEmpty(content))
        {
            // 匹配开头的 #Tag + 空格
            var regex = new Regex(@"^#[^\s]+\s*");
            return regex.Replace(content, "").Trim();
        }
        return value;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

// 2. 提取标签 (只获取开头的 #标签)
public class NoteTagConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string content && !string.IsNullOrEmpty(content))
        {
            // 匹配任意位置的第一个标签
            var match = Regex.Match(content, @"#[^\s]+");
            if (match.Success)
            {
                return match.Value;
            }
        }
        return "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

// 3. 标签可见性 (如果没有标签则隐藏 TextBlock)
public class TagVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string content && !string.IsNullOrEmpty(content))
        {
            var match = Regex.Match(content, @"#[^\s]+");
            if (match.Success) return Visibility.Visible;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}
