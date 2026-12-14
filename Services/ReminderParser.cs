using System;
using System.Text.RegularExpressions;

namespace FlashNote.Services;

public static class ReminderParser
{
    private static readonly Regex Delay = new(@"(?<![\d.-])(?<minutes>\d{1,4})\s*分钟后", RegexOptions.CultureInvariant);
    private static readonly Regex Time = new(
        @"(?<![\d:：])(?<day>今天|明天|后天|下周[一二三四五六日天])?\s*(?<period>早上|上午|中午|下午|晚上)?\s*" +
        @"(?<hour>\d{1,2}|[一二两三四五六七八九十]{1,3})(?:[:：](?<min>\d{2})|点(?:(?<half>半)|(?<min>\d{1,2})分?)?)(?![\d:：])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static DateTime? Parse(string text, DateTime? selectedDay, DateTime now)
    {
        // Only consider the first line. Never change the user's original Markdown.
        text = text[..Math.Min(text.Length, 200)].Split('\n')[0];
        var delay = Delay.Match(text);
        if (delay.Success && int.TryParse(delay.Groups["minutes"].Value, out int minutes) && minutes > 0)
            return now.AddMinutes(minutes);
        var match = Time.Match(text);
        if (!match.Success) return null;
        var day = match.Groups["day"].Value;
        var period = match.Groups["period"].Value;
        if (selectedDay == null && day == "" && period == "") return null;
        var date = selectedDay?.Date ?? day switch
        {
            "明天" => now.Date.AddDays(1),
            "后天" => now.Date.AddDays(2),
            _ when day.StartsWith("下周") => now.Date.AddDays(7 - ((int)now.DayOfWeek + 6) % 7 +
                "一二三四五六日".IndexOf(day[2] == '天' ? '日' : day[2])),
            _ => now.Date
        };
        var hourText = match.Groups["hour"].Value;
        int hour = int.TryParse(hourText, out var number) ? number :
            Array.IndexOf(new[] { "零","一","二","三","四","五","六","七","八","九","十","十一","十二" }, hourText.Replace('两','二'));
        int minute = match.Groups["half"].Success ? 30 :
            int.TryParse(match.Groups["min"].Value, out var m) ? m : 0;
        if (hour is < 0 or > 23 || minute > 59 || (period != "" && hour > 12)) return null;
        if (period is "下午" or "晚上" or "中午" && hour < 12) hour += 12;
        if (period is "上午" or "早上" && hour == 12) hour = 0;
        if (hour == 0 && minute == 0) return null; // Date-only notes use midnight.
        return date.AddHours(hour).AddMinutes(minute);
    }
}
