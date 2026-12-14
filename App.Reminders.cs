using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using FlashNote.Models;

namespace FlashNote;

public partial class App
{
    private readonly HashSet<(string Library, string Id, DateTime Target)> _notified = [];
    private IReadOnlyList<NoteModel> _scheduled = [];
    private Window? _notice;
    private string? _noticeLibrary;

    private void UpdateReminders(IReadOnlyList<NoteModel> notes)
    {
        _scheduled = notes;
        CheckDayAndReminders();
    }

    private void CheckDayAndReminders()
    {
        if (_closing || _viewModel == null || _configService == null) return;
        var now = DateTime.Now;
        if (_day != now.Date)
        {
            _day = now.Date;
            _notified.Clear();
            _ = _viewModel.RefreshAsync();
            ApplyPreferences();
            return;
        }
        var id = _configService.CurrentLibraryId;
        if (_noticeLibrary != id || !_configService.EnableReminders) _notice?.Close();
        if (!_configService.EnableReminders || _notice != null || _notesHidden || _managerWindow?.IsEnabled == false) return;
        var pending = _scheduled.Where(n => n.LibraryPath == _observedDataService?.LibraryPath &&
            n.TargetDate >= now.Date && n.TargetDate <= now && !_notified.Contains((id,n.Id,n.TargetDate.Value))).ToArray();
        if (pending.Length == 0) return;
        foreach (var n in pending) _notified.Add((id, n.Id, n.TargetDate!.Value));
        _noticeLibrary = id;
        // Never expose the contents of the note in a desktop notification.
        var area = SystemParameters.WorkArea;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = $"今天有 {pending.Length} 条待办已到提醒时间", FontSize = 15 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,14,0,0) };
        panel.Children.Add(buttons);
        var notice = new Window
        {
            Title = "FlashNote · 到期提醒", Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, Topmost = true, ShowInTaskbar = false,
            Left = Math.Max(area.Left, area.Right - 350), Top = Math.Max(area.Top, area.Bottom - 155)
        };
        _notice = notice;
        notice.Closed += (_, _) => _notice = null;
        var view = new Button { Content = "查看今天", Padding = new Thickness(10,5,10,5) };
        view.Click += (_, _) =>
        {
            notice.Close();
            if (_managerWindow?.IsVisible == false) ShowManagerWindow();
            _viewModel.SelectCategory("今天", clearSearch: true);
            _managerWindow?.Activate();
        };
        buttons.Children.Add(view);
        var snooze = new Button { Content = "延后 10 分钟", Padding = new Thickness(10,5,10,5), Margin = new Thickness(8,0,0,0) };
        snooze.Click += (_, _) =>
        {
            notice.Close();
            if (id != _configService.CurrentLibraryId) return;
            foreach (var n in pending) _viewModel.SnoozeCommand.Execute(n);
        };
        buttons.Children.Add(snooze);
        notice.Show();
    }
}
