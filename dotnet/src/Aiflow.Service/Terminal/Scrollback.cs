namespace Aiflow.Service.Terminal;

/// <summary>
/// The last <see cref="Capacity"/> bytes a terminal printed: a late viewer gets them first. Not thread safe: the
/// terminal holds its lock.
/// </summary>
public sealed class Scrollback(int capacity = Scrollback.DefaultCapacity)
{
    /// <summary>About 1 MB of output.</summary>
    public const int DefaultCapacity = 1024 * 1024;

    // how far into the kept bytes the start of the first whole line is looked for once the start was dropped
    private const int LineLookup = 4096;

    private readonly byte[] _ring = new byte[capacity];
    private int _start;
    private int _count;
    private bool _wrapped;

    public int Capacity => capacity;

    public void Append(ReadOnlySpan<byte> data)
    {
        if (data.Length >= capacity)
        {
            data[^capacity..].CopyTo(_ring);
            (_start, _count, _wrapped) = (0, capacity, true);
            return;
        }

        var end = (_start + _count) % capacity;
        var first = Math.Min(data.Length, capacity - end);
        data[..first].CopyTo(_ring.AsSpan(end));
        data[first..].CopyTo(_ring);
        var overflow = _count + data.Length - capacity;
        if (overflow > 0)
        {
            _start = (_start + overflow) % capacity;
            _count = capacity;
            _wrapped = true;
        }
        else
        {
            _count += data.Length;
        }
    }

    /// <summary>
    /// The kept bytes in order. Once the start was dropped they begin at the next line, so that the viewer does not get
    /// half a character or half an escape sequence first.
    /// </summary>
    public byte[] Snapshot()
    {
        var all = new byte[_count];
        var first = Math.Min(_count, capacity - _start);
        _ring.AsSpan(_start, first).CopyTo(all);
        _ring.AsSpan(0, _count - first).CopyTo(all.AsSpan(first));
        if (!_wrapped)
        {
            return all;
        }

        var newline = all.AsSpan(0, Math.Min(all.Length, LineLookup)).IndexOf((byte)'\n');
        return newline < 0 ? all : all[(newline + 1)..];
    }
}
