using System.Globalization;
using System.Text;

namespace Aiflow.Args;

/// <summary>Python's <c>int(text)</c> and <c>float(text)</c> for argument types: null where Python raises <c>ValueError</c>.</summary>
internal static class ArgNumbers
{
    /// <summary>
    /// <c>int(text)</c>: spaces around, an optional sign, decimal digits (any script) with single underscores between
    /// them. A number beyond <see cref="long"/> is refused.
    /// </summary>
    public static long? Int(string text)
    {
        var digits = Digits(text.Trim(), allowDot: false);
        return digits is not null && long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
    }

    /// <summary><c>float(text)</c>: a decimal number with an optional exponent, <c>inf</c>, <c>infinity</c>, <c>nan</c>.</summary>
    public static double? Float(string text)
    {
        var s = text.Trim();
        var body = s.TrimStart('+', '-');
        var negative = s.StartsWith('-');
        if (s.Length - body.Length <= 1)
        {
            switch (body.ToLowerInvariant())
            {
                case "inf" or "infinity":
                    return negative ? double.NegativeInfinity : double.PositiveInfinity;
                case "nan":
                    return double.NaN;
            }
        }

        var digits = Digits(s, allowDot: true);
        return digits is not null && double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d
            : null;
    }

    // the text with ASCII digits and without the underscores between digits; null for a misplaced underscore
    private static string? Digits(string s, bool allowDot)
    {
        if (s.Length == 0)
        {
            return null;
        }

        var output = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '_')
            {
                if (i == 0 || i == s.Length - 1 || !char.IsDigit(s[i - 1]) || !char.IsDigit(s[i + 1]))
                {
                    return null;
                }

                continue;
            }

            if (char.IsDigit(c))
            {
                output.Append((char)('0' + (int)char.GetNumericValue(c)));
            }
            else if (c is '+' or '-' || (allowDot && c is '.' or 'e' or 'E'))
            {
                output.Append(c);
            }
            else
            {
                return null;
            }
        }

        return output.ToString();
    }
}
