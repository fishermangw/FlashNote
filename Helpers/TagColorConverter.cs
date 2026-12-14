using System;
using System.Globalization;
using System.Linq;
using FlashNote.Services;
using System.Windows.Data;
using System.Windows.Media;

namespace FlashNote.Helpers;

public class TagColorConverter : IValueConverter
{
    // 【优化】调整色板为更深、对比度更高的颜色 (Material Design 700/800 level)
    // 解决了“颜色太浅看不清”的问题，同时保持明度统一
    // 【优化】调整色板为低饱和度、莫兰迪色系 (Low Saturation / Pastel)
    // 用于左侧色条和标签文字，追求统一和谐的视觉效果
    private static readonly SolidColorBrush[] _palette = 
    {
        new(System.Windows.Media.Color.FromRgb(239, 154, 154)), // Red 200
        new(System.Windows.Media.Color.FromRgb(206, 147, 216)), // Purple 200
        new(System.Windows.Media.Color.FromRgb(159, 168, 218)), // Indigo 200
        new(System.Windows.Media.Color.FromRgb(129, 212, 250)), // Light Blue 200
        new(System.Windows.Media.Color.FromRgb(128, 203, 196)), // Teal 200
        new(System.Windows.Media.Color.FromRgb(165, 214, 167)), // Green 200
        new(System.Windows.Media.Color.FromRgb(230, 238, 156)), // Lime 200
        new(System.Windows.Media.Color.FromRgb(255, 224, 130)), // Amber 200
        new(System.Windows.Media.Color.FromRgb(255, 171, 145)), // Deep Orange 200
        new(System.Windows.Media.Color.FromRgb(188, 170, 164)), // Brown 200
        new(System.Windows.Media.Color.FromRgb(176, 190, 197)), // Blue Grey 200
    };

    // 较深色板，用于文字显示 (Material Design 700)
    private static readonly SolidColorBrush[] _darkPalette = 
    {
        new(System.Windows.Media.Color.FromRgb(211, 47, 47)),   // Red 700
        new(System.Windows.Media.Color.FromRgb(123, 31, 162)),  // Purple 700
        new(System.Windows.Media.Color.FromRgb(48, 63, 159)),   // Indigo 700
        new(System.Windows.Media.Color.FromRgb(2, 136, 209)),   // Light Blue 700
        new(System.Windows.Media.Color.FromRgb(0, 121, 107)),   // Teal 700
        new(System.Windows.Media.Color.FromRgb(56, 142, 60)),   // Green 700
        new(System.Windows.Media.Color.FromRgb(175, 180, 43)),  // Lime 700
        new(System.Windows.Media.Color.FromRgb(255, 160, 0)),   // Amber 700
        new(System.Windows.Media.Color.FromRgb(230, 74, 25)),   // Deep Orange 700
        new(System.Windows.Media.Color.FromRgb(93, 64, 55)),    // Brown 700
        new(System.Windows.Media.Color.FromRgb(69, 90, 100)),   // Blue Grey 700
    };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string content && !string.IsNullOrEmpty(content))
        {
            // 匹配内容中的第一个标签
            var tag = NoteTags.Extract(content).FirstOrDefault();
            if (tag != null)
            {
                // Stable across launches and devices.
                uint hash = 2166136261;
                foreach (var ch in tag.ToUpperInvariant()) hash = unchecked((hash ^ ch) * 16777619);
                int index = (int)(hash % _palette.Length);
                
                // 如果参数包含 "Text"，返回深色；否则返回浅色（背景用）
                if (parameter?.ToString() == "Text")
                {
                    return _darkPalette[index];
                }
                return _palette[index];
            }
        }
        
        // 默认颜色
        return new SolidColorBrush(System.Windows.Media.Color.FromRgb(224, 224, 224)); // 浅灰
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) 
        => throw new NotImplementedException();
}
