using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FlashNote.Helpers;

// 1. 返回 "今"、"明" 或 null (用于大字显示)
public class DateStatusConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DateTime date)
        {
            var today = DateTime.Today;
            var target = date.Date;

            if (target == today) return "今";
            if (target == today.AddDays(1)) return "明";
        }
        return null; // 普通日期不返回文字
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

// 2. 判断是否为普通日期 (用于控制 月/日 布局的显示)
// 如果是今/明，返回 Collapsed；如果是普通日期，返回 Visible
public class DateToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DateTime date)
        {
            var today = DateTime.Today;
            var target = date.Date;
            // 如果是今天或明天，隐藏普通日期显示
            if (target == today || target == today.AddDays(1)) return Visibility.Collapsed;
            return Visibility.Visible;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

// 3. 获取月份 (如 1)
public class DateMonthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DateTime date) return date.Month.ToString();
        return "";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}

// 4. 获取日期 (如 31)
public class DateDayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DateTime date) return date.Day.ToString();
        return "";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
}
