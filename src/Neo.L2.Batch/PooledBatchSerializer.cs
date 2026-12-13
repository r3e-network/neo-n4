namespace Neo.L2.Batch;

/// <summary>
/// Compatibility API for callers that require an owned byte array. Use
/// <see cref="BatchSerializer.WriteTo"/> to reuse a caller-owned buffer.
/// </summary>
/// <remarks>See doc.md §7.2 and §8.3. Both overloads preserve the canonical encoding.</remarks>
public static class PooledBatchSerializer
{
    /// <summary>Encode a commitment. The optional pool size is retained for compatibility.</summary>
    public static byte[] Serialize(L2BatchCommitment commitment, int? poolSize = null)
    {
        ArgumentNullException.ThrowIfNull(commitment);
        if (poolSize < 0)
            throw new ArgumentOutOfRangeException(nameof(poolSize), "poolSize must be non-negative");
        return BatchSerializer.Encode(commitment);
    }

    /// <summary>Encode V2 public inputs. The optional pool size is retained for compatibility.</summary>
    public static byte[] Serialize(PublicInputs inputs, int? poolSize = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (poolSize < 0)
            throw new ArgumentOutOfRangeException(nameof(poolSize), "poolSize must be non-negative");
        return PublicInputsSerializer.Encode(inputs);
    }
}
