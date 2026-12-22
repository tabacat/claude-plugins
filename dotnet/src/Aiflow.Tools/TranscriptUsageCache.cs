using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>
/// One message with usage of a Claude transcript: the model, its tokens and the time stamp. Plain values: the parsed line
/// of the log is not kept.
/// </summary>
public sealed record SessionMessage(string Model, long Input, long Output, long CacheRead, long CacheWrite,
    long CacheWrite1H, string? At)
{
    /// <summary>The tokens as the usage object of a model (input, output, cache_read, cache_write, cache_write_1h).</summary>
    public JsonObject Usage() => new()
    {
        ["input"] = Input,
        ["output"] = Output,
        ["cache_read"] = CacheRead,
        ["cache_write"] = CacheWrite,
        ["cache_write_1h"] = CacheWrite1H,
    };
}

/// <summary>
/// The messages with usage of the transcript files. A file that did not change (write time and length) is not read; a file
/// that only grew is read from the end of its last complete line. The cache holds up to <paramref name="limit"/> messages
/// over all files: the files used longest ago go first, the file just read stays.
/// </summary>
public sealed class TranscriptUsageCache(int limit)
{
    // the bytes at the start and before the reading position that tell a grown file from a replaced one
    private const int CheckBytes = 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _files = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _byUse = new(); // the last used file is the last one
    private long _messages;

    /// <summary>The cached files, the one used longest ago first.</summary>
    public IReadOnlyList<string> Files
    {
        get
        {
            lock (_lock)
            {
                return [.. _byUse.Select(e => e.Path)];
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _files.Clear();
            _byUse.Clear();
            _messages = 0;
        }
    }

    /// <summary>
    /// The messages with usage of one file: id → message; streaming writes one message several times: the last record
    /// wins. The answer never changes later. A missing file throws <see cref="FileNotFoundException"/>.
    /// </summary>
    public IReadOnlyDictionary<string, SessionMessage> Messages(string path)
    {
        // one stat for both: what is appended after it is read the next time
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("no such file", path);
        }

        var (written, length) = (info.LastWriteTimeUtc, info.Length);
        Entry? known;
        lock (_lock)
        {
            known = _files.GetValueOrDefault(path)?.Value;
            if (known is not null)
            {
                Touch(known);
                if (known.Written == written && known.Length == length)
                {
                    return known.Messages;
                }
            }
        }

        var entry = Read(path, written, length, known);
        Keep(entry);
        return entry.Messages;
    }

    private void Touch(Entry entry)
    {
        var node = _files[entry.Path];
        _byUse.Remove(node);
        _byUse.AddLast(node);
    }

    private void Keep(Entry entry)
    {
        lock (_lock)
        {
            if (_files.Remove(entry.Path, out var old))
            {
                Drop(old);
            }

            _files[entry.Path] = _byUse.AddLast(entry);
            _messages += entry.Weight;
            while (_messages > limit && _byUse.First is { } first && first != _byUse.Last)
            {
                _files.Remove(first.Value.Path);
                Drop(first);
            }
        }
    }

    private void Drop(LinkedListNode<Entry> node)
    {
        _byUse.Remove(node);
        _messages -= node.Value.Weight;
    }

    private static Entry Read(string path, DateTime written, long length, Entry? known)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var grown = known is not null && known.Offset > 0 && length > known.Length
            && Check(stream, known.Offset).AsSpan().SequenceEqual(known.Check);

        // a copy: the messages given before stay as they are
        var messages = grown
            ? new OrderedDictionary<string, SessionMessage>(known!.Complete, StringComparer.Ordinal)
            : new OrderedDictionary<string, SessionMessage>(StringComparer.Ordinal);
        var lines = grown ? known!.Lines : 0;
        var position = grown ? known!.Offset : 0;
        stream.Position = position;

        var buffer = new byte[64 * 1024];
        var have = 0; // the start of a line that has no end yet
        while (position < length)
        {
            if (have == buffer.Length)
            {
                Array.Resize(ref buffer, buffer.Length * 2);
            }

            var n = stream.Read(buffer, have, (int)Math.Min(buffer.Length - have, length - position));
            if (n == 0)
            {
                break;
            }

            position += n;
            var (start, scan, end) = (0, have, have + n);
            while (Array.IndexOf(buffer, (byte)'\n', scan, end - scan) is var newline and >= 0)
            {
                Add(messages, path, buffer.AsSpan(start, newline - start), lines++);
                start = scan = newline + 1;
            }

            have = end - start;
            Buffer.BlockCopy(buffer, start, buffer, 0, have);
        }

        var offset = position - have;
        var all = messages;
        if (have > 0)
        {
            // The last line has no end: it counts now, but it can still be in writing, so the next read starts at it.
            all = new OrderedDictionary<string, SessionMessage>(messages, StringComparer.Ordinal);
            if (!Add(all, path, buffer.AsSpan(0, have), lines))
            {
                all = messages;
            }
        }

        return new Entry(path, written, length, offset, lines, Check(stream, offset), messages, all);
    }

    // the hash of the first and the last bytes before the reading position
    private static byte[] Check(FileStream stream, long offset)
    {
        var size = (int)Math.Min(CheckBytes, offset);
        var bytes = new byte[size * 2];
        stream.Position = 0;
        var n = stream.ReadAtLeast(bytes.AsSpan(0, size), size, throwOnEndOfStream: false);
        stream.Position = offset - size;
        n += stream.ReadAtLeast(bytes.AsSpan(size, size), size, throwOnEndOfStream: false);
        return SHA256.HashData(bytes.AsSpan(0, n));
    }

    private static bool Add(OrderedDictionary<string, SessionMessage> messages, string path, ReadOnlySpan<byte> line, int number)
    {
        if (line.IndexOf("\"usage\""u8) < 0 || !AiflowJson.TryParse(Utf8.GetString(line), out var node))
        {
            return false; // without usage: not parsed, most lines are such
        }

        if (node is not JsonObject obj || obj["message"] is not JsonObject msg || msg["usage"] is not JsonObject usage)
        {
            return false;
        }

        var model = JsonRead.Truthy(msg["model"]) ? JsonRead.Str(msg["model"]) : "?";
        if (model == "<synthetic>")
        {
            return false;
        }

        var id = JsonRead.Truthy(msg["id"]) ? JsonRead.Str(msg["id"]) : $"{path}:{number}";
        messages[id] = Transcripts.MessageOf(string.Intern(model), usage, JsonRead.AsString(obj["timestamp"]));
        return true;
    }

    // Offset, Lines, Complete: where the last complete line ends, the count of lines before it and their messages.
    // Messages: with the line without an end.
    private sealed record Entry(string Path, DateTime Written, long Length, long Offset, int Lines, byte[] Check,
        OrderedDictionary<string, SessionMessage> Complete, OrderedDictionary<string, SessionMessage> Messages)
    {
        public int Weight => Math.Max(1, Messages.Count);
    }
}
