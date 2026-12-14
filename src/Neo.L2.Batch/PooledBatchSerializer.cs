namespace Neo.L2.Batch;

/// <summary>
/// Compatibility shim for callers written against the former pooled encoder.
/// It performs no pooling: both overloads delegate to the canonical encoders.
/// </summary>
/// <remarks>
/// See doc.md §7.2 and §8.3. The original pooled implementation re-implemented the
/// commitment layout and dropped every validation guard in
/// <see cref="BatchSerializer"/>; it was reduced to this shim so that a single
/// validated encoder remains the source of truth. The name is retained only for
/// source compatibility — for a real allocation-free path, call
/// <see cref="BatchSerializer.WriteTo"/> with a caller-owned buffer instead.
/// </remarks>
public static class PooledBatchSerializer
{
    /// <summary>Encode a commitment. <paramref name="poolSize"/> is accepted and ignored.</summary>
    public static byte[] Serialize(L2BatchCommitment commitment, int? poolSize = null)
    {
        ArgumentNullException.ThrowIfNull(commitment);
        if (poolSize < 0)
            throw new ArgumentOutOfRangeException(nameof(poolSize), "poolSize must be non-negative");
        return BatchSerializer.Encode(commitment);
    }

    /// <summary>Encode V2 public inputs. <paramref name="poolSize"/> is accepted and ignored.</summary>
    public static byte[] Serialize(PublicInputs inputs, int? poolSize = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (poolSize < 0)
            throw new ArgumentOutOfRangeException(nameof(poolSize), "poolSize must be non-negative");
        return PublicInputsSerializer.Encode(inputs);
    }
}
