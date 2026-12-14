using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace FlashNote.Services;

internal sealed record QuickDraft(string Text, DateTime? Date);

internal static class QuickDraftStore
{
    private static string FileName(string libraryId)
    {
        var id = Guid.Parse(libraryId).ToString("N");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashNote", "drafts");
        if (LibraryIO.IsLink(folder)) throw new IOException();
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, id + ".bin");
    }

    public static void Save(string libraryId, QuickDraft draft)
    {
        var file = FileName(libraryId);
        if (draft.Text.Length == 0 && draft.Date == null)
        {
            File.Delete(file);
            return;
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(draft);
        try { LibraryIO.AtomicWriteBytes(file, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static QuickDraft? Load(string libraryId)
    {
        var file = FileName(libraryId);
        if (!File.Exists(file) || LibraryIO.IsLink(file)) return null;
        var clear = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<QuickDraft>(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
