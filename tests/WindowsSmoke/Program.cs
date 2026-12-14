using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using FlashNote;
using FlashNote.Services;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // WPF queues Application.OnStartup. Never pump this dispatcher, run the app,
        // show a window or construct user-backed services in this smoke process.
        using var disabled = Dispatcher.CurrentDispatcher.DisableProcessing();
        var app = new App();
        app.InitializeComponent();
        Check(app.Resources["CardBackground"] is SolidColorBrush, "App.xaml resources");
        app.ApplyTheme("high-contrast");
        Check(app.Resources["PrimaryText"] is SolidColorBrush brush && brush.Color.R > 200,
            "high contrast palette");
        app.ApplyTheme("default");

        var dock = new DockWindow();
        var opened = 0;
        dock.OpenInputRequested += () => opened++;
        var items = dock.ContextMenu.Items.OfType<MenuItem>().ToArray();
        items.Single(i => Equals(i.Header, "快速输入")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(opened == 1, "quick input menu routing");
        dock.SetNotesHidden(true);
        Check(items.Any(i => Equals(i.Header, "恢复所有悬浮便签")), "restore notes menu");
        dock.UpdateStatusDistribution(1, 2, 0, 0);
        Check(Find<Border>(dock, "Body").Background is LinearGradientBrush gradient &&
              gradient.GradientStops.Count == 4, "dock status distribution");

        var quick = new MainWindow();
        var input = Find<TextBox>(quick, "InputBox");
        Check(input.AcceptsReturn && BindingOperations.GetBinding(input, TextBox.TextProperty)
              is { Path.Path: "InputText", UpdateSourceTrigger: UpdateSourceTrigger.PropertyChanged },
            "multiline draft binding");

        var manager = new ManagerWindow(new object(), () => { });
        Check(Find<ListBox>(manager, "NotesListBox").ItemTemplate?.LoadContent() is FrameworkElement,
            "note card template");
        Check(BindingOperations.GetBinding(Find<ComboBox>(manager, "CategoryPicker"),
              ItemsControl.ItemsSourceProperty)?.Path.Path == "Categories", "category selector");
        Check(GlobalHotkeyService.IsValidShortcut("Ctrl+Alt+N") &&
              !GlobalHotkeyService.IsValidShortcut("Shift+X"), "hotkey validation");
        Check(app.ServiceProvider is null && !dock.IsVisible && !manager.IsVisible && !quick.IsVisible,
            "no application startup or visible windows");
    }

    private static T Find<T>(Window window, string name) where T : FrameworkElement =>
        window.FindName(name) as T ?? throw new InvalidOperationException($"Missing {name}");

    private static void Check(bool passed, string scenario)
    {
        if (!passed) throw new InvalidOperationException("FAILED: " + scenario);
        Console.WriteLine("PASS: " + scenario);
    }
}
