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
        var dialog = new System.Windows.Forms.FolderBrowserDialog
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

        if (string.IsNullOrEmpty(name))
        {
            System.Windows.MessageBox.Show("请输入笔记库名称", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            NameTextBox.Focus();
            return;
        }

        if (string.IsNullOrEmpty(basePath))
        {
            System.Windows.MessageBox.Show("请选择笔记库位置", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 构造完整的笔记库路径：选择的目录 + 笔记库名称
        // 这样可以确保每个笔记库都有自己的独立文件夹
        var libraryPath = Path.Combine(basePath, name);

        // 验证路径 (验证的是最终的子文件夹路径)
        if (!_libraryManager.ValidateLibraryPath(libraryPath, out var errorMessage))
        {
            System.Windows.MessageBox.Show($"路径无效：{errorMessage}\n目标路径: {libraryPath}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // 创建笔记库
        try
        {
            // 注意：传入的是完整的子文件夹路径
            var library = _libraryManager.CreateLibrary(name, libraryPath);
            LibraryName = library.Name;
            LibraryPath = library.Path;
            Success = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"创建失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
