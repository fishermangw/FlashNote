using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FlashNote.ViewModels;

namespace FlashNote;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        
        // 初始化透明，防止闪现
        this.Opacity = 0; 

        DataContextChanged += (_, args) =>
        {
            if (_viewModel != null) _viewModel.RequestClose -= HideWindow;
            _viewModel = args.NewValue as MainViewModel;
            if (_viewModel != null) _viewModel.RequestClose += HideWindow;
        };

        // 每次显示窗口时，重置状态并播放进入动画
        this.IsVisibleChanged += (s, e) => 
        {
            if (this.IsVisible)
            {
                this.Opacity = 0;
                this.Activate();
                FocusInput();
                // 播放进场动画
                PerformFadeIn();
            }
        };
    }

    // 全局快捷键复用同一个窗口，Alt+F4 只隐藏，保留未提交草稿。
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = true;
        if (IsVisible) Dispatcher.InvokeAsync(() => { if (IsLoaded) Hide(); });
    }

    public void FocusInput()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            InputBox.Focus();
            Keyboard.Focus(InputBox);
            InputBox.CaretIndex = InputBox.Text?.Length ?? 0;
        }), DispatcherPriority.Input);
    }

    private void PerformFadeIn()
    {
        var sb = new Storyboard();

        // 1. 透明度 0 -> 1
        var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fadeAnim, this);
        Storyboard.SetTargetProperty(fadeAnim, new PropertyPath(Window.OpacityProperty));

        // 2. 缩放 0.95 -> 1.0
        var scaleAnimX = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        var scaleAnimY = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        
        Storyboard.SetTarget(scaleAnimX, CardScale);
        Storyboard.SetTargetProperty(scaleAnimX, new PropertyPath("ScaleX"));
        Storyboard.SetTarget(scaleAnimY, CardScale);
        Storyboard.SetTargetProperty(scaleAnimY, new PropertyPath("ScaleY"));

        sb.Children.Add(fadeAnim);
        sb.Children.Add(scaleAnimX);
        sb.Children.Add(scaleAnimY);
        sb.Begin();
    }

    public void HideWindow()
    {
        // 避免重复触发
        if (!IsVisible) return;

        var sb = new Storyboard();

        // 1. 透明度 1 -> 0
        var fadeAnim = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200));
        Storyboard.SetTarget(fadeAnim, this);
        Storyboard.SetTargetProperty(fadeAnim, new PropertyPath(Window.OpacityProperty));

        // 2. 缩放 1.0 -> 0.95
        var scaleAnimX = new DoubleAnimation(1.0, 0.95, TimeSpan.FromMilliseconds(200));
        var scaleAnimY = new DoubleAnimation(1.0, 0.95, TimeSpan.FromMilliseconds(200));
        
        Storyboard.SetTarget(scaleAnimX, CardScale);
        Storyboard.SetTargetProperty(scaleAnimX, new PropertyPath("ScaleX"));
        Storyboard.SetTarget(scaleAnimY, CardScale);
        Storyboard.SetTargetProperty(scaleAnimY, new PropertyPath("ScaleY"));

        sb.Children.Add(fadeAnim);
        sb.Children.Add(scaleAnimX);
        sb.Children.Add(scaleAnimY);

        // 动画结束后，真正的隐藏窗口
        sb.Completed += (s, e) => 
        {
            this.Hide();
            this.Opacity = 0; // 确保完全隐藏
        };

        sb.Begin();
    }

    private void OnBackgroundClicked(object sender, MouseButtonEventArgs e)
    {
        HideWindow();
    }

    // 显式指定命名空间解决冲突
    private void InputBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift) return; // 换行
            
            e.Handled = true;
            _viewModel?.SubmitCommand.Execute(null); // 提交
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideWindow();
        }
        else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = Services.ImageService.TryPasteImage(this, InputBox);
        }
    }
}
