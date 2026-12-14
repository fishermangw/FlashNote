using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlashNote.Models;

namespace FlashNote.Services;

// Single use per sync. The baseline is the last content confirmed on BOTH sides,
// never a timestamp or a cache of what we hoped to push.
internal sealed class SyncFiles(string configDirectory, string repository, string branch)
{
    private sealed record Baseline(string? Common, string? Conflict = null);
    private readonly Dictionary<string, Dictionary<string, Baseline>> _pending = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex ImageLink = new(@"!\[[^\]\r\n]*\]\(\.\./images/([^/\\)\r\n]+)\)",
        RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
    private int _uploaded, _downloaded;
    internal int Conflicts { get; private set; }
    internal int Missing { get; private set; }
    internal bool LocalChanged { get; private set; }
    internal string Summary => $"上传 {_uploaded}，下载 {_downloaded}，待处理冲突 {Conflicts}，缺少图片 {Missing}。";

    private string StatePath(LibraryInfo library)
    {
        var key = $"{repository}\n{branch}\n{library.Id}\n{Path.GetFullPath(library.Path)}";
        return Checked(Path.Combine(configDirectory, "sync-state", NoteDocument.Hash(Utf8.GetBytes(key)) + ".json"));
    }

    private static Dictionary<string, Baseline> ReadState(string path)
    {
        if (!File.Exists(path)) return new(Names);
        var data = JsonSerializer.Deserialize<Dictionary<string, Baseline>>(ReadBytes(path));
        return new Dictionary<string, Baseline>(data ?? throw new InvalidDataException(), Names);
    }

    internal void SaveState()
    {
        foreach (var (path, state) in _pending)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            LibraryIO.AtomicWrite(path, JsonSerializer.Serialize(state));
        }
    }

    internal static IReadOnlyList<CloudLibrary> ListLibraries(string root)
    {
        var result = new List<CloudLibrary>();
        if (!Directory.Exists(Checked(root))) return result;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var id = Path.GetFileName(Checked(dir));
            if (!Guid.TryParseExact(id, "D", out var guid) || guid == Guid.Empty) continue;
            var file = Checked(Path.Combine(dir, "library.json"));
            if (!File.Exists(file))
            {
                // v1.0.4 had no library manifest. Never guess identity from a local display name.
                result.Add(new CloudLibrary(id, $"未命名笔记库 {id[..8]}"));
                continue;
            }
            var meta = JsonSerializer.Deserialize<CloudLibrary>(ReadBytes(file));
            if (meta == null || !Names.Equals(meta.Id, id) || string.IsNullOrWhiteSpace(meta.Name) ||
                meta.Name.Length > 255 || meta.Name.Any(char.IsControl)) throw new InvalidDataException();
            result.Add(meta);
        }
        return result;
    }

    internal void Merge(IEnumerable<LibraryInfo> libraries, string root)
    {
        foreach (var library in libraries)
        {
            if (!library.SyncEnabled) continue;
            if (!Guid.TryParseExact(library.Id, "D", out var id) || id == Guid.Empty ||
                !Directory.Exists(Checked(library.Path)))
                throw new InvalidOperationException("本地笔记库不存在或标识无效，请重新关联。");
            var marker = LibraryManager.ReadLibraryId(library.Path);
            if (marker == null)
                throw new InvalidOperationException("请先在本机逐一打开已授权的旧版笔记库，以便确认笔记库标识，然后再同步。");
            if (!Names.Equals(marker, library.Id))
                throw new InvalidOperationException("笔记库目录的标识与配置不一致，请检查路径后重新关联。");
            var remote = Checked(Path.Combine(root, library.Id));
            Directory.CreateDirectory(remote);
            var manifest = Checked(Path.Combine(remote, "library.json"));
            if (!File.Exists(manifest))
            {
                var label = LibraryIO.IsSafeName(library.Name) ? library.Name : $"笔记库 {library.Id[..8]}";
                LibraryIO.AtomicWrite(manifest, JsonSerializer.Serialize(new CloudLibrary(library.Id, label)));
            }

            var path = StatePath(library);
            var state = ReadState(path);
            _pending.Add(path, state);

            var localNotes = Checked(Path.Combine(library.Path, "Notes"));
            var cloudNotes = Checked(Path.Combine(remote, "notes"));
            Directory.CreateDirectory(localNotes);
            Directory.CreateDirectory(cloudNotes);
            var localRefs = new HashSet<string>(Names);
            var remoteRefs = new HashSet<string>(Names);
            foreach (var name in Files(localNotes).Union(Files(cloudNotes), Names))
                MergeFile(library.Path, remote, "notes/" + name, state, localRefs, remoteRefs);

            foreach (var name in localRefs.Union(remoteRefs, Names))
                MergeFile(library.Path, remote, "images/" + name, state, localRefs, remoteRefs);
            MergeFile(library.Path, remote, "tags.json", state, localRefs, remoteRefs);
        }
    }

    private static IEnumerable<string> Files(string dir) =>
        Directory.EnumerateFiles(dir, "*.md", SearchOption.TopDirectoryOnly).Select(p => Path.GetFileName(p));

    private void MergeFile(string localRoot, string cloudRoot, string key,
        Dictionary<string, Baseline> state, HashSet<string> localRefs, HashSet<string> remoteRefs)
    {
        var local = FilePath(localRoot, key, true);
        var cloud = FilePath(cloudRoot, key, false);
        var localData = ReadFile(local, key, localRefs, out var localFields, out _);
        var cloudData = ReadFile(cloud, key, remoteRefs, out _, out var scrubCloud);
        if (key.StartsWith("images/", StringComparison.Ordinal) && cloudData == null &&
            (localData == null || !localRefs.Contains(Path.GetFileName(key))))
        {
            // A remote reference alone must not cause an unrelated local file to be uploaded.
            Missing++;
            return;
        }
        if (localData == null && cloudData == null) return;

        // Remove local-only fields also from legacy remote documents, without importing them.
        if (scrubCloud) Write(cloud, cloudData!);
        var localHash = localData == null ? null : NoteDocument.Hash(localData);
        var remoteHash = cloudData == null ? null : NoteDocument.Hash(cloudData);
        state.TryGetValue(key, out var baseline);

        if (localHash == remoteHash)
        {
            state[key] = new Baseline(localHash);
        }
        // A missing file is not a deletion. A real deletion travels as a Markdown tombstone.
        else if (localData != null && (cloudData == null || baseline?.Common == remoteHash))
        {
            Write(cloud, localData);
            state[key] = new Baseline(localHash);
            _uploaded++;
        }
        else if (cloudData != null && (localData == null || baseline?.Common == localHash))
        {
            WriteLocal(localRoot, key, local, cloudData, localFields);
            LocalChanged = true;
            state[key] = new Baseline(remoteHash);
            _downloaded++;
        }
        else if (cloudData != null)
        {
            // Unknown common ancestor or concurrent edits: leave both originals untouched.
            var backup = ConflictPath(localRoot, key, remoteHash!);
            if (!File.Exists(backup) || NoteDocument.Hash(ReadBytes(backup)) != remoteHash)
                Write(backup, cloudData);
            state[key] = new Baseline(baseline?.Common, remoteHash);
            Conflicts++;
        }
    }

    private static string Checked(string path) =>
        LibraryIO.IsLink(path) ? throw new InvalidDataException() : path;

    private static string FilePath(string root, string key, bool local)
    {
        if (key == "tags.json") return Checked(Path.Combine(root, key));
        var parts = key.Split('/');
        if (parts.Length != 2 || !LibraryIO.IsSafeName(parts[1])) throw new InvalidDataException();
        if (parts[0] == "notes" && parts[1].EndsWith(".md", StringComparison.OrdinalIgnoreCase) &&
            LibraryIO.IsSafeName(Path.GetFileNameWithoutExtension(parts[1])))
            return Checked(Path.Combine(root, local ? "Notes" : "notes", parts[1]));
        if (parts[0] == "images" && IsImage(parts[1]))
            return Checked(Path.Combine(root, "images", parts[1]));
        throw new InvalidDataException();
    }

    private static bool IsImage(string name) => LibraryIO.IsSafeName(name) && name.Length <= 240 && name[0] != '.' &&
        name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' or '.') &&
        Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif";

    private static byte[] ReadBytes(string path)
    {
        if (new FileInfo(Checked(path)).Length > 64 * 1024 * 1024)
            throw new InvalidOperationException("单个同步文件超过 64 MB，请先检查笔记和附件。");
        return File.ReadAllBytes(path);
    }

    private static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Checked(path))!);
        LibraryIO.AtomicWriteBytes(path, data);
    }

    private static byte[]? ReadFile(string path, string key, HashSet<string> images, out string localFields, out bool scrub)
    {
        scrub = false;
        localFields = string.Empty;
        if (!File.Exists(path)) return null;
        var bytes = ReadBytes(path);
        if (key.StartsWith("images/", StringComparison.Ordinal)) return bytes;
        var text = Utf8.GetString(bytes).TrimStart('\uFEFF');
        if (key == "tags.json")
        {
            if (JsonSerializer.Deserialize<List<TagModel>>(text) is not { } tags ||
                tags.Any(t => t == null || string.IsNullOrWhiteSpace(t.Name))) throw new InvalidDataException();
            return bytes;
        }

        var id = Path.GetFileNameWithoutExtension(key);
        var note = NoteDocument.Parse(bytes, string.Empty, id) ?? throw new InvalidDataException();
        foreach (Match match in ImageLink.Matches(note.Content))
            if (IsImage(match.Groups[1].Value)) images.Add(match.Groups[1].Value);

        // Keep Markdown verbatim. Only project front matter into its portable form.
        var fields = new StringBuilder();
        var hasId = false;
        var portable = new StringBuilder("---\n");
        using var reader = new StringReader(text);
        reader.ReadLine();
        while (reader.ReadLine() is { } line && line.Trim() != "---")
        {
            var field = line.Split(':', 2)[0].Trim().ToLowerInvariant();
            if (field == "id" && line.Contains(':')) hasId = true;
            if (field is "device" or "folder")
            {
                scrub = true;
                if (field == "folder") fields.Append(line).Append('\n');
                continue;
            }
            if (field == "image")
            {
                var value = line[(line.IndexOf(':') + 1)..].Trim();
                var image = value.StartsWith("../images/", StringComparison.Ordinal) ? value[10..] : value;
                if (!IsImage(image)) { scrub = true; continue; }
                images.Add(image);
            }
            portable.Append(line).Append('\n');
        }
        if (!hasId) throw new InvalidDataException();
        localFields = fields.ToString();
        portable.Append("---\n").Append(reader.ReadToEnd());
        return Utf8.GetBytes(portable.ToString());
    }

    private static void WriteLocal(string root, string key, string path, byte[] data, string fields)
    {
        if (key.StartsWith("notes/", StringComparison.Ordinal))
        {
            if (File.Exists(path))
                DataService.SaveHistory(root, Path.GetFileNameWithoutExtension(key), ReadBytes(path));
            // Do not import any remote device identity. A local anonymous ID also avoids remigration on restart.
            data = Utf8.GetBytes(Utf8.GetString(data).Insert(4, $"device: {LibraryIO.DeviceId}\n" + fields));
        }
        Write(path, data);
    }

    private static string ConflictPath(string root, string key, string hash)
    {
        if (!Regex.IsMatch(hash, @"\A[0-9A-F]{64}\z")) throw new InvalidDataException();
        return Checked(Path.Combine(root, "conflicts", hash + Path.GetExtension(key)));
    }

    internal IReadOnlyList<SyncConflict> ListConflicts(LibraryInfo library)
    {
        var items = new List<SyncConflict>();
        foreach (var (key, item) in ReadState(StatePath(library)))
        {
            if (item.Conflict == null) continue;
            var local = FilePath(library.Path, key, true);
            var remote = ConflictPath(library.Path, key, item.Conflict);
            if (NoteDocument.Hash(ReadBytes(remote)) != item.Conflict)
                throw new InvalidOperationException("冲突副本已变化，请重新同步。");
            items.Add(new SyncConflict(key, local, remote, NoteDocument.Hash(ReadBytes(local)), item.Conflict));
        }
        return items;
    }

    internal void Resolve(LibraryInfo library, SyncConflict item, bool keepRemote)
    {
        var statePath = StatePath(library);
        var state = ReadState(statePath);
        if (!state.TryGetValue(item.FileName, out var record) || record.Conflict != item.RemoteHash)
            throw new InvalidOperationException("冲突状态已变化，请重新同步。");
        var local = FilePath(library.Path, item.FileName, true);
        var remote = ConflictPath(library.Path, item.FileName, item.RemoteHash);
        var localBytes = ReadBytes(local);
        var remoteBytes = ReadBytes(remote);
        if (NoteDocument.Hash(localBytes) != item.LocalHash || NoteDocument.Hash(remoteBytes) != item.RemoteHash)
            throw new InvalidOperationException("冲突内容已变化，请重新比较。");

        if (keepRemote)
        {
            ReadFile(local, item.FileName, new(), out var fields, out _);
            Write(ConflictPath(library.Path, item.FileName, item.LocalHash), localBytes);
            WriteLocal(library.Path, item.FileName, local, remoteBytes, fields);
        }
        state[item.FileName] = new Baseline(item.RemoteHash);
        LibraryIO.AtomicWrite(statePath, JsonSerializer.Serialize(state));
    }
}
