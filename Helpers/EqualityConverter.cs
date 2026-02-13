using System;
using System.Globalization;
using System.Windows.Data;

namespace FlashNote.Helpers;

public class EqualityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        // 比较当前选中的分类 (values[0]) 和按钮绑定的分类 (values[1])
        if (values.Length >= 2)
        {
            var selectedCategory = values[0]?.ToString();
            var buttonCategory = values[1]?.ToString();
            return string.Equals(selectedCategory, buttonCategory);
        }
        return false;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        // 显式使用 System.Windows.Data.Binding 避免歧义
        return new object[] { System.Windows.Data.Binding.DoNothing, System.Windows.Data.Binding.DoNothing };
    }
}
