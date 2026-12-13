using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Aiflow.Core;

/// <summary>
/// A table of texts whose values are (ru, en) pairs: reading a value gives the text in the interface language
/// (<c>LDict</c> of <c>aiflow_core.py</c>). A value added as one text is given as it is. Keys keep the order they
/// were added in.
/// </summary>
public sealed class LDict<TKey> : IReadOnlyDictionary<TKey, string>
    where TKey : notnull
{
    private readonly Dictionary<TKey, (string Ru, string? En)> _values = [];
    private readonly List<TKey> _order = [];

    public int Count => _order.Count;

    public IEnumerable<TKey> Keys => _order;

    public IEnumerable<string> Values => _order.Select(k => this[k]);

    public string this[TKey key] => Text(_values[key]);

    /// <summary>Adds a pair: the reader gets <paramref name="ru"/> or <paramref name="en"/> by the language.</summary>
    public void Add(TKey key, string ru, string en)
    {
        _values.Add(key, (ru, en));
        _order.Add(key);
    }

    /// <summary>Adds a text that is the same in every language.</summary>
    public void Add(TKey key, string text)
    {
        _values.Add(key, (text, null));
        _order.Add(key);
    }

    public bool ContainsKey(TKey key) => _values.ContainsKey(key);

    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out string value)
    {
        if (_values.TryGetValue(key, out var pair))
        {
            value = Text(pair);
            return true;
        }

        value = null;
        return false;
    }

    public IEnumerator<KeyValuePair<TKey, string>> GetEnumerator() =>
        _order.Select(k => new KeyValuePair<TKey, string>(k, this[k])).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static string Text((string Ru, string? En) pair) => pair.En is null ? pair.Ru : Lang.L(pair.Ru, pair.En);
}
