namespace Aiflow.Tools;

/// <summary>The output of a command as the text of an error.</summary>
internal static class CommandText
{
    /// <summary>The first <paramref name="n"/> characters.</summary>
    internal static string Head(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary><paramref name="a"/>, or <paramref name="b"/> when it is empty.</summary>
    internal static string Or(string a, string b) => a.Length > 0 ? a : b;
}
