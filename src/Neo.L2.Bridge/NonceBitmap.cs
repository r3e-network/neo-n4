namespace Neo.L2.Bridge;

/// <summary>Tracks exact nonce membership, allocating a word only for occupied groups of 64.</summary>
/// <remarks>See doc.md §15.2 and §15.3. The caller owns synchronization and the scope keys.</remarks>
internal sealed class NonceBitmap<TScope> where TScope : notnull
{
    private readonly Dictionary<(TScope Scope, ulong Word), ulong> _words = new();

    internal long Count { get; private set; }

    private static ulong Bit(ulong nonce) => 1UL << (int)(nonce & 63);

    internal bool Contains(TScope scope, ulong nonce)
        => (_words.GetValueOrDefault((scope, nonce >> 6)) & Bit(nonce)) != 0;

    internal bool Add(TScope scope, ulong nonce)
    {
        var key = (scope, nonce >> 6);
        var bits = _words.GetValueOrDefault(key);
        var bit = Bit(nonce);
        if ((bits & bit) != 0) return false;
        _words[key] = bits | bit;
        Count++;
        return true;
    }

    internal void Remove(TScope scope, ulong nonce)
    {
        var key = (scope, nonce >> 6);
        var bits = _words.GetValueOrDefault(key);
        var bit = Bit(nonce);
        if ((bits & bit) == 0) return;
        if (bits == bit) _words.Remove(key);
        else _words[key] = bits & ~bit;
        Count--;
    }
}
