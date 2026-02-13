using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FlashNote.Services;

namespace FlashNote;

public enum DockSide { Left, Right, Top, Bottom, None }

public partial class DockWindow : Window
{
    private System.Windows.Point _startDragPos;

    public DockSide CurrentDockSide { get; private set; } = DockSide.Right;

    // 事件定义：打开输入窗口和管理窗口
    public event Action? OpenInputRequested;
    public event Action? OpenManagerRequested;

    public DockWindow()
    {
        InitializeComponent();
        
        this.Loaded += (s, e) => {
            try 
            {
                var screen = WpfScreenHelper.Screen.GetScreenFrom(this);
                this.Left = screen.WorkingArea.Right - this.Width;
                this.Top = screen.WorkingArea.Top + 100;
                SnapToEdge(false);
                // 确保初始化时显示正确的胶囊形状
                UpdateAppearance(false);
            }
            catch
            {
                this.Left = 100;
                this.Top = 100;
                SnapToEdge(false);
                UpdateAppearance(false);
            }
        };
    }

    private void OnManageClick(object sender, RoutedEventArgs e)
    {
        OpenManagerRequested?.Invoke();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        // 【修复】显式引用 System.Windows.Application
        System.Windows.Application.Current.Shutdown();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startDragPos = new System.Windows.Point(this.Left, this.Top);
        
        Body.BeginAnimation(Border.WidthProperty, null);
        Body.BeginAnimation(Border.HeightProperty, null);
        Body.BeginAnimation(Border.CornerRadiusProperty, null);
        this.BeginAnimation(Window.LeftProperty, null);
        this.BeginAnimation(Window.TopProperty, null);

        CurrentDockSide = DockSide.None;
        UpdateAppearance(false);
        this.UpdateLayout();

        try 
        { 
            this.DragMove(); 
        }
        catch { }

        double movedDistance = Math.Sqrt(Math.Pow(this.Left - _startDragPos.X, 2) + Math.Pow(this.Top - _startDragPos.Y, 2));

        if (movedDistance < 5)
        {
            SnapToEdge(true); 
            // 触发打开管理窗口事件（点击dock打开管理窗口）
            OpenManagerRequested?.Invoke();
        }
        else
        {
            SnapToEdge(true);
        }
    }

    private void SnapToEdge(bool animate)
    {
        double targetLeft = this.Left;
        double targetTop = this.Top;

        try
        {
            var currentScreen = WpfScreenHelper.Screen.GetScreenFrom(this);
            var workArea = currentScreen.WorkingArea;

            double currentCenterX = this.Left + (this.ActualWidth / 2);
            double currentCenterY = this.Top + (this.ActualHeight / 2);
            
            double distLeft = Math.Abs(currentCenterX - workArea.Left);
            double distRight = Math.Abs(currentCenterX - workArea.Right);
            double distTop = Math.Abs(currentCenterY - workArea.Top);
            double distBottom = Math.Abs(currentCenterY - workArea.Bottom);

            double minDist = Math.Min(distLeft, Math.Min(distRight, Math.Min(distTop, distBottom)));

            if (minDist == distLeft)
            {
                CurrentDockSide = DockSide.Left;
                targetLeft = workArea.Left;
            }
            else if (minDist == distRight)
            {
                CurrentDockSide = DockSide.Right;
                targetLeft = workArea.Right - 40; 
            }
            else if (minDist == distTop)
            {
                CurrentDockSide = DockSide.Top;
                targetTop = workArea.Top;
            }
            else 
            {
                CurrentDockSide = DockSide.Bottom;
                targetTop = workArea.Bottom - 40; 
            }
        }
        catch
        {
            CurrentDockSide = DockSide.Right;
        }

        if (animate)
        {
            DoubleAnimation moveLeft = new DoubleAnimation(targetLeft, TimeSpan.FromMilliseconds(400)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            DoubleAnimation moveTop = new DoubleAnimation(targetTop, TimeSpan.FromMilliseconds(400)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            
            this.BeginAnimation(Window.LeftProperty, moveLeft);
            this.BeginAnimation(Window.TopProperty, moveTop);
        }
        else
        {
            this.BeginAnimation(Window.LeftProperty, null);
            this.BeginAnimation(Window.TopProperty, null);
            this.Left = targetLeft;
            this.Top = targetTop;
        }

        UpdateAppearance(animate);
    }

    private void UpdateAppearance(bool animate)
    {
        CornerRadius targetRadius;
        double targetWidth = 40;
        double targetHeight = 40;
        Visibility indicatorVisibility = Visibility.Visible;
        
        System.Windows.HorizontalAlignment indicatorHAlign = System.Windows.HorizontalAlignment.Center;
        System.Windows.VerticalAlignment indicatorVAlign = System.Windows.VerticalAlignment.Center;
        
        double indicatorWidth = 4;
        double indicatorHeight = 20;
        Thickness indicatorMargin = new Thickness(0);

        switch (CurrentDockSide)
        {
            case DockSide.Left:
                targetRadius = new CornerRadius(0, 12, 12, 0);
                targetHeight = 80;
                indicatorHAlign = System.Windows.HorizontalAlignment.Right;
                indicatorMargin = new Thickness(0, 0, 4, 0);
                break;
            case DockSide.Right:
                targetRadius = new CornerRadius(12, 0, 0, 12);
                targetHeight = 80;
                indicatorHAlign = System.Windows.HorizontalAlignment.Left;
                indicatorMargin = new Thickness(4, 0, 0, 0);
                break;
            case DockSide.Top:
                targetRadius = new CornerRadius(0, 0, 12, 12);
                targetWidth = 80;
                indicatorVAlign = System.Windows.VerticalAlignment.Bottom;
                indicatorWidth = 20;
                indicatorHeight = 4;
                indicatorMargin = new Thickness(0, 0, 0, 4);
                break;
            case DockSide.Bottom:
                targetRadius = new CornerRadius(12, 12, 0, 0);
                targetWidth = 80;
                indicatorVAlign = System.Windows.VerticalAlignment.Top;
                indicatorWidth = 20;
                indicatorHeight = 4;
                indicatorMargin = new Thickness(0, 4, 0, 0);
                break;
            case DockSide.None: 
            default:
                targetRadius = new CornerRadius(20);
                indicatorVisibility = Visibility.Collapsed;
                break;
        }

        if (animate)
        {
            AnimateTo(Body, Border.CornerRadiusProperty, Body.CornerRadius, targetRadius);
            AnimateTo(Body, Border.WidthProperty, Body.ActualWidth, targetWidth);
            AnimateTo(Body, Border.HeightProperty, Body.ActualHeight, targetHeight);
        }
        else
        {
            Body.BeginAnimation(Border.CornerRadiusProperty, null);
            Body.BeginAnimation(Border.WidthProperty, null);
            Body.BeginAnimation(Border.HeightProperty, null);
            
            Body.CornerRadius = targetRadius;
            Body.Width = targetWidth;
            Body.Height = targetHeight;
        }

        Indicator.Visibility = indicatorVisibility;
        if (indicatorVisibility == Visibility.Visible)
        {
            Indicator.HorizontalAlignment = indicatorHAlign;
            Indicator.VerticalAlignment = indicatorVAlign;
            Indicator.Width = indicatorWidth;
            Indicator.Height = indicatorHeight;
            Indicator.Margin = indicatorMargin;
        }
        IconText.Visibility = indicatorVisibility;
    }

    private void AnimateTo(UIElement target, DependencyProperty property, object fromValue, object toValue)
    {
        AnimationTimeline anim;
        if (property == Border.CornerRadiusProperty)
        {
            anim = new CornerRadiusAnimation 
            { 
                From = (CornerRadius)fromValue,
                To = (CornerRadius)toValue, 
                Duration = TimeSpan.FromMilliseconds(250), 
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } 
            };
        }
        else 
        {
            anim = new DoubleAnimation 
            { 
                From = (double)fromValue,
                To = (double)toValue, 
                Duration = TimeSpan.FromMilliseconds(250), 
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } 
            };
        }
        target.BeginAnimation(property, anim);
    }
}

public class CornerRadiusAnimation : AnimationTimeline
{
    public CornerRadius? From { get; set; }
    public CornerRadius? To { get; set; }
    public IEasingFunction? EasingFunction { get; set; }
    public override Type TargetPropertyType => typeof(CornerRadius);
    protected override Freezable CreateInstanceCore() => new CornerRadiusAnimation();

    public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
    {
        double progress = animationClock.CurrentProgress ?? 0.0;
        if (EasingFunction != null) progress = EasingFunction.Ease(progress);

        CornerRadius fromVal = From ?? (CornerRadius)defaultOriginValue;
        CornerRadius toVal = To ?? (CornerRadius)defaultDestinationValue;

        return new CornerRadius(
            fromVal.TopLeft + (toVal.TopLeft - fromVal.TopLeft) * progress,
            fromVal.TopRight + (toVal.TopRight - fromVal.TopRight) * progress,
            fromVal.BottomRight + (toVal.BottomRight - fromVal.BottomRight) * progress,
            fromVal.BottomLeft + (toVal.BottomLeft - fromVal.BottomLeft) * progress
        );
    }
}
