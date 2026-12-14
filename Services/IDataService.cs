using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlashNote.Models;
using FlashNote.ViewModels;

namespace FlashNote.Services;

public sealed record PendingSchedule(int Overdue, int Today, int Tomorrow, int Other, IReadOnlyList<NoteModel> Reminders);

public interface IDataService
{
    event Action? NotesChanged;

    string LibraryPath { get; }
    void InvalidateCache();
    void SetLibraryPath(string libraryPath);
    Task AddNoteAsync(NoteModel note);
    Task DeleteNoteAsync(string id);
    Task RestoreNoteAsync(string id);
    Task<List<string>> GetHistoryAsync(string id);
    Task RestoreHistoryAsync(string id, string path);
    Task UpdateNoteAsync(NoteModel note);
    Task<List<NoteModel>> SearchNotesAsync(string keyword, string category, DateTime? filterDate, SortMode sortMode);
    Task<PendingSchedule> GetPendingScheduleAsync(DateTime today);
    Task<List<NoteModel>> GetTodayPendingNotesAsync(int limit);
    Task<List<string>> GetDynamicTagsAsync();
}
