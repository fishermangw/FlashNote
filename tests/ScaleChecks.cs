using System.Diagnostics;
using FlashNote.Services;
using FlashNote.ViewModels;

// Optional timing probe. Use isolated synthetic notes, never a user's real library.
internal static class ScaleChecks
{
    internal static async Task RunAsync(string root)
    {
        var library = new DataService(root);
        var today = DateTime.Today;
        var created = 0;
        foreach (var count in new[] { 1_000, 10_000 })
        {
            while (created < count)
            {
                int index = created++;
                string id = $"note-{index}";
                string tag = index % 10 == 0 ? "#工作" : "#工作报告";
                string file = $"---\nid: {id}\ncreated: {today.AddMinutes(index):O}\n" +
                    $"target: {today.AddDays(index == 0 ? -1 : 1):O}\nschema: 2\n---\n\n" +
                    $"{tag} 检查项目 {index} 的进度\n\n{new string('文', 180)}\n";
                File.WriteAllText(Path.Combine(root, "Notes", id + ".md"), file);
            }
            library.InvalidateCache();
            var timer = Stopwatch.StartNew();
            var all = await library.SearchNotesAsync("", "全部", null, SortMode.CreatedDate);
            long load = timer.ElapsedMilliseconds;
            if (all.Count != count || all[^1].Id != "note-0") throw new InvalidDataException("Unexpected load result");
            timer.Restart();
            var due = await library.GetPendingScheduleAsync(today);
            long schedule = timer.ElapsedMilliseconds;
            if (due.Overdue != 1 || due.Tomorrow != count - 1) throw new InvalidDataException("Wrong schedule totals");
            var timings = new List<long>();
            for (int i = 0; i < 7; i++)
            {
                timer.Restart();
                var hits = await library.SearchNotesAsync("#工作 进度", "全部", null, SortMode.PinnedFirst);
                timings.Add(timer.ElapsedMilliseconds);
                if (hits.Count != count / 10) throw new InvalidDataException("Unexpected tag search results");
            }
            Console.WriteLine($"PASS: {count} notes, first read {load} ms, schedule {schedule} ms, median cached tag + keyword search {timings.Order().ElementAt(3)} ms");
        }
    }
}
