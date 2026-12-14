using System;
using System.IO;
using System.Windows;
using FlashNote.Services;

namespace FlashNote;

public partial class NewLibraryDialog : Window
{
    private readonly LibraryManager _libraryManager;
    public string LibraryName { get; private set; } = string.Empty;
    public string LibraryPath { get; private set; } = string.Empty;
    public bool Success { get; private set; } = false;

    public NewLibraryDialog(LibraryManager libraryManager)
    {
        InitializeComponent();
        _libraryManager = libraryManager;
        
        // 设置默认路径
        PathTextBox.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "FlashNote"
        );
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择笔记库存储位置",
            ShowNewFolderButton = true
        };

        if (!string.IsNullOrEmpty(PathTextBox.Text))
        {
            if (Directory.Exists(PathTextBox.Text))
            {
                dialog.SelectedPath = PathTextBox.Text;
            }
        }

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            PathTextBox.Text = dialog.SelectedPath;
        }
    }

    private void OnCreateClick(object sender, RoutedEventArgs e)
    {
        // 验证输入
        var name = NameTextBox.Text.Trim();
        var basePath = PathTextBox.Text.Trim();

        if (!LibraryIO.IsSafeName(name))
        {
            System.Windows.MessageBox.Show("请输入有效的文件夹名称，不能包含路径分隔符。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            NameTextBox.Focus();
            return;
        }

        if (string.IsNullOrEmpty(basePath))
        {
            System.Windows.MessageBox.Show("请选择笔记库位置", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var library = _libraryManager.CreateLibrary(name, Path.Combine(basePath, name));
            LibraryName = library.Name;
            LibraryPath = library.Path;
            Success = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"创建失败，{LibraryManager.ExplainFailure(ex)}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
