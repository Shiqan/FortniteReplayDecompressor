using System.Diagnostics.CodeAnalysis;

namespace Unreal.Core;

internal sealed class KeyList<TKey, TValue> where TKey : notnull
{
    private readonly List<TValue> _vals = [];
    private readonly Dictionary<TKey, int> _keys = [];
    public int Length => _vals.Count;

    public int Count(Func<TValue, bool> func) => _vals.Count(func);

    public void Add(TKey key, TValue val)
    {
        if (_keys.TryAdd(key, _vals.Count))
        {
            _vals.Add(val);
        }
    }

    public bool TryGetIndex(TKey key, out int index) => _keys.TryGetValue(key, out index);

    public bool TryGetValue(int keyId, [NotNullWhen(returnValue: true)] out TValue? val)
    {
        val = default;

        if (keyId >= 0 && keyId < _vals.Count && _vals[keyId] is { } found)
        {
            val = found;
            return true;
        }

        return false;
    }

    public bool TryGetValue(TKey key, [NotNullWhen(returnValue: true)] out TValue? val)
    {
        if (_keys.TryGetValue(key, out var id) && _vals[id] is { } found)
        {
            val = found;
            return true;
        }

        val = default;

        return false;
    }

    public Dictionary<TOutKey, TOutElement> ToDictionary<TOutKey, TOutElement>(Func<TKey, TOutKey> key, Func<TValue, TOutElement> val)
        where TOutKey : notnull
    {
        var vals = new Dictionary<TOutKey, TOutElement>(_keys.Count);

        foreach (var kvp in _keys)
        {
            var itemVal = _vals[kvp.Value];

            vals.Add(key(kvp.Key), val(itemVal));
        }

        return vals;
    }

    public TValue this[int index] => _vals[index];
}
