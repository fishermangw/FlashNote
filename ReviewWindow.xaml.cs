using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FlashNote.Services;

namespace FlashNote;

// Plain-text previews only. Never render Markdown or resolve external links in a comparison.
internal sealed record ReviewItem(string Name, string Description, string? LeftPath = null, string? RightPath = null);

public partial class ReviewWindow : Window
{
    private readonly IReadOnlyList<ReviewItem> _items;
    internal int Index => Choices.SelectedIndex;
    internal bool UseOther { get; private set; }

    internal ReviewWindow(Window owner, string title, string help, IReadOnlyList<ReviewItem> items,
        string first, string? other = null, string left = "预览", string right = "云端")
    {
        _items = items;
        InitializeComponent();
        Owner = owner;
        Title = title;
        Help.Text = help;
        First.Content = first;
        Other.Content = other;
        if (other == null) Other.Visibility = Visibility.Collapsed;
        if (items[0].RightPath == null) Second.Width = new GridLength(0);
        LeftLabel.Text = left;
        RightLabel.Text = right;
        Choices.DisplayMemberPath = nameof(ReviewItem.Name);
        Choices.ItemsSource = items;
        Choices.SelectedIndex = 0;
    }

    private async void SelectionChangedAsync(object sender, SelectionChangedEventArgs e)
    {
        int index = Index;
        if (index < 0) return;
        First.IsEnabled = Other.IsEnabled = false;
        var item = _items[index];
        try
        {
            var a = item.LeftPath == null ? item.Description : await PreviewAsync(item.LeftPath);
            var b = item.RightPath == null ? "" : await PreviewAsync(item.RightPath);
            if (index != Index) return;
            LeftPreview.Text = a;
            RightPreview.Text = b;
            First.IsEnabled = Other.IsEnabled = true;
        }
        catch
        {
            if (index != Index) return;
            LeftPreview.Text = "无法安全地打开此版本，请刷新后重试。";
            RightPreview.Clear();
        }
    }

    private static async Task<string> PreviewAsync(string path)
    {
        if (LibraryIO.IsLink(path)) throw new IOException();
        var info = new FileInfo(path);
        if (!info.Exists) return "文件不存在";
        if (info.Extension.ToLowerInvariant() is not (".md" or ".json"))
            return $"附件 · {info.Length:N0} 字节";
        using var reader = File.OpenText(path);
        var buffer = new char[32768];
        int count = await reader.ReadBlockAsync(buffer);
        return new string(buffer, 0, count) + (count == buffer.Length ? "\n…（仅显示开头）" : "");
    }

    private void ChooseFirst(object sender, RoutedEventArgs e) => DialogResult = true;
    private void ChooseOther(object sender, RoutedEventArgs e) { UseOther = true; DialogResult = true; }
}
