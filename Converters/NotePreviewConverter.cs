using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Data;

namespace FlashNote.Converters
{
    public class NotePreviewConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string text)
            {
                // 移除 Markdown 图片链接 ![...](...)
                string cleanText = Regex.Replace(text, @"!\[.*?\]\(.*?\)", "");
                
                // 移除开头的标签 (例如 #Tag) 以避免预览和标签重复显示
                cleanText = Regex.Replace(cleanText, @"^\s*#[^\s]+\s*", "");
                
                // 移除多余空行
                cleanText = cleanText.Trim();
                
                // 截取预览长度 (例如 100 字符)
                if (cleanText.Length > 100)
                {
                    cleanText = cleanText.Substring(0, 100) + "...";
                }
                
                return cleanText;
            }
            return value;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
