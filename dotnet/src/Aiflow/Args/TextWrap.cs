using System.Text.RegularExpressions;

namespace Aiflow.Args;

/// <summary>
/// Wraps a text to lines of a width: words break after hyphens, a word longer than the line is cut, whitespace at the
/// line ends is dropped. The text is already one line of single spaces.
/// </summary>
internal static partial class TextWrap
{
    public static List<string> Wrap(string text, int width)
    {
        var chunks = WordSeparator().Split(text).Where(c => c.Length > 0).Reverse().ToList();
        var lines = new List<string>();
        while (chunks.Count > 0)
        {
            var line = new List<string>();
            var length = 0;
            if (chunks[^1].Trim().Length == 0 && lines.Count > 0)
            {
                chunks.RemoveAt(chunks.Count - 1);
            }

            while (chunks.Count > 0 && length + chunks[^1].Length <= width)
            {
                length += chunks[^1].Length;
                line.Add(chunks[^1]);
                chunks.RemoveAt(chunks.Count - 1);
            }

            if (chunks.Count > 0 && chunks[^1].Length > width)
            {
                LongWord(chunks, line, length, width);
            }

            if (line.Count > 0 && line[^1].Trim().Length == 0)
            {
                line.RemoveAt(line.Count - 1);
            }

            if (line.Count > 0)
            {
                lines.Add(string.Concat(line));
            }
        }

        return lines;
    }

    // as much of the word as fits, cut after its last hyphen when there is one
    private static void LongWord(List<string> chunks, List<string> line, int length, int width)
    {
        var spaceLeft = width < 1 ? 1 : width - length;
        var chunk = chunks[^1];
        var end = spaceLeft;
        if (chunk.Length > spaceLeft)
        {
            var hyphen = chunk.LastIndexOf('-', Math.Max(spaceLeft - 1, 0));
            if (spaceLeft > 0 && hyphen > 0 && chunk[..hyphen].Any(c => c != '-'))
            {
                end = hyphen + 1;
            }
        }

        line.Add(chunk[..end]);
        chunks[^1] = chunk[end..];
    }

    // the pieces of a line: whitespace, a dash of two or more hyphens between words, a word or its part up to a hyphen
    [GeneratedRegex("""([\t\n\x0b\x0c\r\x20]+|(?<=[\w!"'&.,?])-{2,}(?=\w)|[^\t\n\x0b\x0c\r\x20]+?(?:-(?:(?<=[^\d\W]{2}-)|(?<=[^\d\W]-[^\d\W]-))(?=[^\d\W]-?[^\d\W])|(?=[\t\n\x0b\x0c\r\x20]|\z)|(?<=[\w!"'&.,?])(?=-{2,}\w)))""")]
    private static partial Regex WordSeparator();
}
