namespace Neo.L2.Bridge;

/// <summary>
/// L2-side cache of <c>NeoHub.TokenRegistry</c> entries. Lookups are bidirectional —
/// L2 contracts ask "what's the canonical L1 asset for this L2 token", and the deposit
/// processor asks "what's the L2 token for this incoming L1 asset?".
/// </summary>
/// <remarks>
/// The registry is updated either through governance messages (kind <see cref="MessageType.Governance"/>)
/// or by direct sync against L1 state. Production implementations should make this thread-safe;
/// this in-memory variant uses a lock.
/// </remarks>
public sealed class AssetRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(UInt160 L1Asset, uint L2ChainId), AssetMapping> _byL1 = new();
    private readonly Dictionary<(UInt160 L2Asset, uint L2ChainId), AssetMapping> _byL2 = new();

    /// <summary>Number of mappings currently registered.</summary>
    public int Count
    {
        get { lock (_gate) return _byL2.Count; }
    }

    /// <summary>Insert or replace a mapping.</summary>
    public void Register(AssetMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(mapping.L1Asset);
        ArgumentNullException.ThrowIfNull(mapping.L2Asset);
        if (mapping.L1Asset.Equals(UInt160.Zero))
            throw new ArgumentException("L1Asset must be non-zero.", nameof(mapping));
        if (mapping.L2Asset.Equals(UInt160.Zero))
            throw new ArgumentException("L2Asset must be non-zero.", nameof(mapping));
        if (mapping.L2ChainId == 0)
            throw new ArgumentOutOfRangeException(nameof(mapping), "L2ChainId must be non-zero (0 is reserved for L1).");
        AssetAmount.ValidateDecimals(mapping.L1Decimals, nameof(mapping.L1Decimals));
        AssetAmount.ValidateDecimals(mapping.L2Decimals, nameof(mapping.L2Decimals));
        lock (_gate)
        {
            var l1Key = (mapping.L1Asset, mapping.L2ChainId);
            var l2Key = (mapping.L2Asset, mapping.L2ChainId);
            if (_byL1.TryGetValue(l1Key, out var oldByL1) && !oldByL1.L2Asset.Equals(mapping.L2Asset))
                _byL2.Remove((oldByL1.L2Asset, oldByL1.L2ChainId));
            if (_byL2.TryGetValue(l2Key, out var oldByL2) && !oldByL2.L1Asset.Equals(mapping.L1Asset))
                _byL1.Remove((oldByL2.L1Asset, oldByL2.L2ChainId));

            _byL1[l1Key] = mapping;
            _byL2[l2Key] = mapping;
        }
    }

    /// <summary>Look up the mapping for an L1 asset on a given L2 chain.</summary>
    public bool TryGetByL1(UInt160 l1Asset, uint l2ChainId, out AssetMapping? mapping)
    {
        ArgumentNullException.ThrowIfNull(l1Asset);
        lock (_gate)
        {
            if (_byL1.TryGetValue((l1Asset, l2ChainId), out var m))
            {
                mapping = m;
                return true;
            }
            mapping = null;
            return false;
        }
    }

    /// <summary>Look up the mapping for a known L2 asset on a specific L2 chain.</summary>
    public bool TryGetByL2(UInt160 l2Asset, uint l2ChainId, out AssetMapping? mapping)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            if (_byL2.TryGetValue((l2Asset, l2ChainId), out var m))
            {
                mapping = m;
                return true;
            }
            mapping = null;
            return false;
        }
    }

    /// <summary>Look up the mapping for a known L2 asset (first matching chain if multiple chains share an L2 asset hash).</summary>
    public bool TryGetByL2(UInt160 l2Asset, out AssetMapping? mapping)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            foreach (var pair in _byL2)
            {
                if (pair.Key.L2Asset.Equals(l2Asset))
                {
                    mapping = pair.Value;
                    return true;
                }
            }
            mapping = null;
            return false;
        }
    }

    /// <summary>Mark an existing chain-scoped mapping active or inactive (governance pause).</summary>
    public bool SetActive(UInt160 l2Asset, uint l2ChainId, bool active)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            var key = (l2Asset, l2ChainId);
            if (!_byL2.TryGetValue(key, out var existing)) return false;
            var updated = existing with { Active = active };
            _byL2[key] = updated;
            _byL1[(existing.L1Asset, existing.L2ChainId)] = updated;
            return true;
        }
    }

    /// <summary>Mark an existing mapping active or inactive across all chains using <paramref name="l2Asset"/>.</summary>
    public bool SetActive(UInt160 l2Asset, bool active)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            List<(UInt160 L2Asset, uint L2ChainId)>? keys = null;
            foreach (var key in _byL2.Keys)
            {
                if (key.L2Asset.Equals(l2Asset))
                    (keys ??= new()).Add(key);
            }
            if (keys is null) return false;
            foreach (var key in keys)
            {
                var existing = _byL2[key];
                var updated = existing with { Active = active };
                _byL2[key] = updated;
                _byL1[(existing.L1Asset, existing.L2ChainId)] = updated;
            }
            return true;
        }
    }

    /// <summary>Snapshot of all currently registered mappings.</summary>
    public IReadOnlyList<AssetMapping> Snapshot()
    {
        lock (_gate)
            return _byL2.Values.ToArray();
    }
}
