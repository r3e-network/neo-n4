namespace Neo.L2.Bridge;

/// <summary>
/// L2-side cache of <c>NeoHub.SharedBridge</c> (doc.md §11.2) entries. Lookups are bidirectional —
/// L2 contracts ask "what's the canonical L1 asset for this L2 token", and the deposit
/// processor asks "what's the L2 token for this incoming L1 asset?".
/// </summary>
/// <remarks>
/// See doc.md §11.2. The registry is updated either through governance messages (kind <see cref="MessageType.Governance"/>)
/// or by direct sync against L1 state. Production implementations should make this thread-safe;
/// this in-memory variant uses a lock.
/// </remarks>
public sealed class AssetRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(UInt160 L1Asset, uint L2ChainId), AssetMapping> _byL1 = new();
    private readonly Dictionary<UInt160, ChainMappings> _byL2 = new();

    // Most L2 hashes occur on a single chain. Allocate an index for other chains only on demand.
    private readonly record struct ChainMappings(AssetMapping First, Dictionary<uint, AssetMapping>? Others = null)
    {
        public AssetMapping? Find(uint chain) =>
            First.L2ChainId == chain ? First : Others?.GetValueOrDefault(chain);

        public ChainMappings Put(AssetMapping mapping)
        {
            if (First.L2ChainId == mapping.L2ChainId) return new(mapping, Others);
            var others = Others ?? new();
            others[mapping.L2ChainId] = mapping;
            return new(First, others);
        }
    }

    /// <summary>Number of mappings currently registered.</summary>
    public int Count
    {
        get { lock (_gate) return _byL1.Count; }
    }

    // UInt160.Deserialize mutates its receiver. Keep dictionary keys and both
    // halves of the mapping private even when callers reuse their address objects.
    private static AssetMapping Copy(AssetMapping mapping) => mapping with
    {
        L1Asset = new UInt160(mapping.L1Asset.GetSpan()),
        L2Asset = new UInt160(mapping.L2Asset.GetSpan()),
    };

    /// <summary>Insert or replace a cached mapping on one chain.</summary>
    /// <exception cref="InvalidOperationException">The two endpoints already identify distinct mappings.</exception>
    public void Register(AssetMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(mapping.L1Asset);
        ArgumentNullException.ThrowIfNull(mapping.L2Asset);
        mapping = Copy(mapping);
        if (mapping.L1Asset.Equals(UInt160.Zero))
            throw new ArgumentException("L1Asset must be non-zero.", nameof(mapping));
        if (mapping.L2Asset.Equals(UInt160.Zero))
            throw new ArgumentException("L2Asset must be non-zero.", nameof(mapping));
        if (mapping.L2ChainId == 0)
            throw new ArgumentOutOfRangeException(nameof(mapping), "L2ChainId must be non-zero (0 is reserved for L1).");
        mapping.ValidatePrecision();
        lock (_gate)
        {
            var chain = mapping.L2ChainId;
            var l1Key = (mapping.L1Asset, chain);
            _byL1.TryGetValue(l1Key, out var oldByL1);
            var hasChains = _byL2.TryGetValue(mapping.L2Asset, out var chains);
            if (hasChains && chains.Find(chain) is { } oldByL2 && oldByL2.L1Asset != mapping.L1Asset)
            {
                if (oldByL1 is not null)
                    throw new InvalidOperationException($"Cannot merge two existing asset mappings on chain {chain}.");
                _byL1.Remove((oldByL2.L1Asset, chain));
            }
            if (oldByL1 is not null && oldByL1.L2Asset != mapping.L2Asset)
                RemoveReverse(oldByL1);

            _byL1[l1Key] = mapping;
            _byL2[mapping.L2Asset] = hasChains ? chains.Put(mapping) : new(mapping);
        }
    }

    private void RemoveReverse(AssetMapping mapping)
    {
        var (first, others) = _byL2[mapping.L2Asset];
        if (others is null)
        {
            _byL2.Remove(mapping.L2Asset);
            return;
        }
        if (first.L2ChainId == mapping.L2ChainId)
        {
            using var entries = others.GetEnumerator();
            entries.MoveNext();
            first = entries.Current.Value;
            others.Remove(first.L2ChainId);
        }
        else
        {
            others.Remove(mapping.L2ChainId);
        }
        _byL2[mapping.L2Asset] = new(first, others.Count == 0 ? null : others);
    }

    /// <summary>Look up the mapping for an L1 asset on a given L2 chain.</summary>
    public bool TryGetByL1(UInt160 l1Asset, uint l2ChainId, out AssetMapping? mapping)
    {
        ArgumentNullException.ThrowIfNull(l1Asset);
        lock (_gate)
        {
            mapping = _byL1.TryGetValue((l1Asset, l2ChainId), out var found) ? Copy(found) : null;
            return mapping is not null;
        }
    }

    /// <summary>Look up the mapping for a known L2 asset on a specific L2 chain.</summary>
    public bool TryGetByL2(UInt160 l2Asset, uint l2ChainId, out AssetMapping? mapping)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            mapping = _byL2.TryGetValue(l2Asset, out var chains) && chains.Find(l2ChainId) is { } found
                ? Copy(found) : null;
            return mapping is not null;
        }
    }

    /// <summary>Look up the first match across chains. Use the chain-specific overload for settlement.</summary>
    public bool TryGetByL2(UInt160 l2Asset, out AssetMapping? mapping)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            mapping = _byL2.TryGetValue(l2Asset, out var chains) ? Copy(chains.First) : null;
            return mapping is not null;
        }
    }

    /// <summary>Mark an existing chain-scoped mapping active or inactive (governance pause).</summary>
    public bool SetActive(UInt160 l2Asset, uint l2ChainId, bool active)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            if (!_byL2.TryGetValue(l2Asset, out var chains) || chains.Find(l2ChainId) is not { } existing)
                return false;
            if (existing.Active != active) _byL2[l2Asset] = chains.Put(UpdateActive(existing, active));
            return true;
        }
    }

    /// <summary>Mark all mappings for this L2 asset active or inactive across chains.</summary>
    public bool SetActive(UInt160 l2Asset, bool active)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        lock (_gate)
        {
            if (!_byL2.TryGetValue(l2Asset, out var chains)) return false;
            if (chains.First.Active != active)
                _byL2[l2Asset] = new(UpdateActive(chains.First, active), chains.Others);
            if (chains.Others is { } others)
            {
                // Replacing a value preserves the dictionary's keys and enumerator.
                foreach (var (chain, mapping) in others)
                    if (mapping.Active != active) others[chain] = UpdateActive(mapping, active);
            }
            return true;
        }
    }

    private AssetMapping UpdateActive(AssetMapping existing, bool active) =>
        _byL1[(existing.L1Asset, existing.L2ChainId)] = existing with { Active = active };

    /// <summary>Snapshot of all currently registered mappings.</summary>
    public IReadOnlyList<AssetMapping> Snapshot()
    {
        lock (_gate)
            return _byL1.Values.Select(Copy).ToArray();
    }
}
