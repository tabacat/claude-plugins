using System.Text;
using Aiflow.Service.Terminal;

namespace Aiflow.Service.Tests;

/// <summary>The ring of the last output of a terminal: order across the wrap, and the cut at a line start.</summary>
public sealed class ScrollbackTests
{
    private static string Kept(Scrollback s) => Encoding.ASCII.GetString(s.Snapshot());

    [Fact]
    public void Output_below_the_capacity_is_kept_whole()
    {
        var s = new Scrollback(16);
        s.Append("abc"u8);
        s.Append("def"u8);

        Assert.Equal("abcdef", Kept(s));
    }

    [Fact]
    public void Wrapped_ring_keeps_the_order_and_starts_at_the_next_line()
    {
        var s = new Scrollback(16);
        s.Append("line1\nline2\n"u8);   // 12 bytes
        s.Append("line3\nab"u8);        // 20 in all: "line1" loses its first 4 bytes

        // kept: "1\nline2\nline3\nab"; the broken first line is dropped
        Assert.Equal("line2\nline3\nab", Kept(s));

        s.Append("cdefghij\n"u8);       // wraps again, over the end of the array
        Assert.Equal("abcdefghij\n", Kept(s));
    }

    [Fact]
    public void Output_larger_than_the_capacity_keeps_its_end()
    {
        var s = new Scrollback(8);
        s.Append("xx"u8);
        s.Append("0123\n456789"u8);

        // the last 8 bytes are "3\n456789"; the snapshot starts after their first newline
        Assert.Equal("456789", Kept(s));
    }

    [Fact]
    public void Wrapped_output_without_a_newline_is_given_as_it_is()
    {
        var s = new Scrollback(4);
        s.Append("abc"u8);
        s.Append("def"u8);

        Assert.Equal("cdef", Kept(s));
    }
}
