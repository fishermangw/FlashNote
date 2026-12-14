using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using FlashNote.Models;

namespace FlashNote.Services;

// 文件名是唯一可信的笔记 ID。Markdown 中的字段不能决定读写路径。
internal static class NoteDocument
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static NoteModel? Parse(byte[] bytes, string libraryPath, string id)
    {
        var offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        using var reader = new StringReader(Utf8.GetString(bytes, offset, bytes.Length - offset));
        if (reader.ReadLine()?.Trim() != "---") return null;

        var note = new NoteModel { Id = id, SourceId = id, LibraryPath = libraryPath, DiskHash = Hash(bytes) };
        var extra = new StringBuilder();
        var hasId = false;
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Trim() == "---")
            {
                if (!hasId) return null;
                note.ExtraMetadata = extra.ToString();
                // 去除写入时添加的一对换行，保留正文空行、行尾空格和原始换行格式。
                var body = reader.ReadToEnd();
                if (body.StartsWith("\r\n", StringComparison.Ordinal)) body = body[2..];
                else if (body.StartsWith('\n')) body = body[1..];
                if (body.EndsWith("\r\n", StringComparison.Ordinal)) body = body[..^2];
                else if (body.EndsWith('\n')) body = body[..^1];
                note.Content = body;
                return note;
            }

            var colon = line.IndexOf(':');
            var key = colon < 0 ? "" : line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "id":
                    if (hasId || !id.Equals(value, StringComparison.OrdinalIgnoreCase)) return null;
                    hasId = true;
                    break;
                case "created":
                    if (DateTime.TryParse(value, out var created)) note.CreatedAt = created;
                    break;
                case "updated":
                    if (DateTime.TryParse(value, out var updated)) note.UpdatedAt = updated;
                    break;
                case "version":
                    if (int.TryParse(value, out var version)) note.Version = Math.Max(1, version);
                    break;
                case "schema":
                    if (!int.TryParse(value, out var schema) || schema is < 1 or > 2) return null;
                    note.SchemaVersion = schema;
                    break;
                case "device": note.DeviceId = value; break;
                case "deleted": note.IsDeleted = IsTrue(value); break;
                case "pinned": note.IsPinned = IsTrue(value); break;
                case "done": note.IsDone = IsTrue(value); break;
                case "image": note.ImageName = value; break;
                case "folder": note.LinkedFolderPath = value; break;
                case "category": note.Category = value; break;
                case "target":
                    if (DateTime.TryParse(value, out var target)) note.TargetDate = target;
                    break;
                default: extra.AppendLine(line); break;
            }
        }
        return null; // 不允许把头部残缺的文件作为空笔记回写。
    }

    private static bool IsTrue(string value) => bool.TryParse(value, out var result) && result;

    public static string Format(NoteModel note)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"id: {note.Id}");
        sb.AppendLine($"created: {note.CreatedAt:o}");
        sb.AppendLine($"updated: {note.UpdatedAt:o}");
        sb.AppendLine($"version: {note.Version}");
        sb.AppendLine($"device: {LibraryIO.DeviceId}");
        sb.AppendLine($"schema: {note.SchemaVersion}");
        sb.AppendLine($"deleted: {note.IsDeleted.ToString().ToLowerInvariant()}");
        sb.AppendLine($"pinned: {note.IsPinned.ToString().ToLowerInvariant()}");
        sb.AppendLine($"done: {note.IsDone.ToString().ToLowerInvariant()}");
        AddOptional("image", note.ImageName);
        AddOptional("folder", note.LinkedFolderPath);
        AddOptional("category", note.Category);
        if (note.TargetDate.HasValue) sb.AppendLine($"target: {note.TargetDate.Value:o}");
        sb.Append(note.ExtraMetadata);
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine(note.Content);
        return sb.ToString();

        void AddOptional(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (value.Contains('\r') || value.Contains('\n'))
                throw new IOException($"笔记属性 {key} 含有换行符，不能保存。");
            sb.AppendLine($"{key}: {value}");
        }
    }
}
