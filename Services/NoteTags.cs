using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FlashNote.Services;

public static class NoteTags
{
    private static readonly Regex Tag = new(
        @"(?<![\p{L}\p{M}\p{N}_#])#[\p{L}\p{M}\p{N}_]+(?:[-/][\p{L}\p{M}\p{N}_]+)*",
        RegexOptions.Compiled);

    public static IEnumerable<string> Extract(string content) =>
        Tag.Matches(content).Select(match => match.Value);

    public static string Rename(string content, string oldTag, string newTag)
    {
        var from = "#" + oldTag.TrimStart('#');
        var to = "#" + newTag.TrimStart('#');
        if (Tag.Match(to).Value != to)
            throw new ArgumentException("标签名称无效。", nameof(newTag));

        return Tag.Replace(content, match =>
            match.Value.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : match.Value);
    }
}
