using FlashNote.Services;

var dir = Directory.CreateTempSubdirectory("FlashNoteChecks-");
try
{
    string Area(string name) => dir.CreateSubdirectory(name).FullName;
    // No user configuration, credentials or network involved.
    Environment.SetEnvironmentVariable("XDG_DATA_HOME", Area("data"));
    Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Area("config"));
    Environment.SetEnvironmentVariable("HOME", Area("home"));
    Directory.SetCurrentDirectory(dir.FullName);
    foreach (var name in new[] { "..", "test.", "x/y", @"x\y", "LPT1.txt", "a:b", "NUL", " .", "A\nB" })
        if (LibraryIO.IsSafeName(name)) throw new Exception("Name validation failed");
    var t = new DateTime(2026, 12, 14, 10, 20, 0);
    foreach (var sample in new (string text, DateTime? expected)[] {
        ("明天下午三点打电话", t.Date.AddDays(1).AddHours(15)),
        ("今天 15:30 开会", t.Date.AddHours(15.5)),
        ("30分钟后", t.AddMinutes(30)),
        ("下周一上午九点", t.Date.AddDays(7).AddHours(9)),
        ("上午十点半", t.Date.AddHours(10.5)),
        ("今天 26:00", null), ("笔记 8:30",null), ("无时间", null)
    })
        if (ReminderParser.Parse(sample.text,null,t) != sample.expected) throw new Exception(sample.text);
    Console.WriteLine("PASS: path and reminder validation");
    await DataChecks.RunAsync(Area("store"));
    await BackupChecks.RunAsync(Area("backup"));
    await SyncChecks.RunAsync(Area("sync"));
    if (args.Contains("--scale")) await ScaleChecks.RunAsync(Area("scale"));
    Console.WriteLine("PASS: all offline checks");
}
finally
{
    Directory.SetCurrentDirectory(AppContext.BaseDirectory);
    dir.Delete(recursive: true);
}

// Only Windows-specific dependencies are substituted. No test should attempt a real login.
namespace FlashNote.Services
{
    public sealed class AuthService
    {
        public bool IsLoggedIn => false;
        public string CurrentUserId => string.Empty;
        public string ReadToken() => throw new InvalidOperationException("Unexpected authentication");
    }
    public static class ImageService
    {
        public static void SetImageFolder(string path) { }
        public static string? GetFullPath(string? name, string? libraryPath = null) => null;
    }
}
namespace FlashNote.ViewModels { public enum SortMode { PinnedFirst, TargetDate, CreatedDate } }
