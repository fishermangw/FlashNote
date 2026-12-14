using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FlashNote.Models;
using FlashNote.ViewModels;

namespace FlashNote.Services;

public interface IDataService
{
    event Action? NotesChanged;

    void SetLibraryPath(string libraryPath);
    Task AddNoteAsync(NoteModel note);
    Task DeleteNoteAsync(string id);
    Task UpdateNoteAsync(NoteModel note);
    Task<List<NoteModel>> SearchNotesAsync(string keyword, string category, DateTime? filterDate, SortMode sortMode);
    Task<List<NoteModel>> GetTodayPendingNotesAsync(int limit);
    Task<List<string>> GetDynamicTagsAsync();
}
