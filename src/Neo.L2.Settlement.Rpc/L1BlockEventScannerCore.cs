using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Neo.Json;
using Neo.L2.Persistence;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// Shared durable Neo L1 block-event scanning engine for L2 bridge, messaging, payout, and
/// forced-inclusion event scanners.
/// </summary>
/// <remarks>
/// See doc.md §10, §11.3, §15.1, §15.2, and §15.4. Verifies persisted parent block hashes on
/// resume (fail-closed on L1 reorgs), enforces finality depth, executes caller notification
/// persistence callbacks within each block before advancing the durable cursor, and releases its
/// lock deterministically.
/// </remarks>
public sealed class L1BlockEventScannerCore : IDisposable
{
    private const byte CursorEncodingVersion = 1;
    private const int CursorLength = 1 + sizeof(uint) + UInt256.Length;

    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _contractHash;
    private readonly IL2KeyValueStore _store;
    private readonly bool _ownsStore;
    private readonly uint _startHeight;
    private readonly uint _finalityDepth;
    private readonly int _maximumBlocksPerScan;
    private readonly byte[] _cursorKey;
    private readonly string _cursorLabel;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private int _disposed;

    /// <summary>Construct a shared durable L1 block-event scanner core.</summary>
    public L1BlockEventScannerCore(
        JsonRpcClient rpc,
        UInt160 contractHash,
        IL2KeyValueStore store,
        byte[] cursorKey,
        uint startHeight,
        uint finalityDepth,
        int maximumBlocksPerScan,
        string cursorLabel,
        bool ownsStore = false)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(contractHash);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(cursorKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(cursorLabel);
        if (contractHash.Equals(UInt160.Zero))
            throw new ArgumentException($"{cursorLabel} contract hash must not be zero", nameof(contractHash));
        if (cursorKey.Length == 0)
            throw new ArgumentException("cursor key must not be empty", nameof(cursorKey));
        if (maximumBlocksPerScan <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(maximumBlocksPerScan), "maximum blocks per scan must be positive");

        _rpc = rpc;
        _contractHash = new UInt160(contractHash.GetSpan());
        _store = store;
        _cursorKey = (byte[])cursorKey.Clone();
        _startHeight = startHeight;
        _finalityDepth = finalityDepth;
        _maximumBlocksPerScan = maximumBlocksPerScan;
        _cursorLabel = cursorLabel;
        _ownsStore = ownsStore;
    }

    /// <summary>Contract hash matched against halted notification emitters.</summary>
    public UInt160 ContractHash => new(_contractHash.GetSpan());

    /// <summary>Backing durable key-value store.</summary>
    public IL2KeyValueStore Store => _store;

    /// <summary>Build the canonical <c>namespace | contractHash(20B) | chainId(4B LE)</c> base key.</summary>
    public static byte[] BuildBaseKey(ReadOnlySpan<byte> keyNamespace, UInt160 contractHash, uint chainId)
    {
        ArgumentNullException.ThrowIfNull(contractHash);
        var key = new byte[keyNamespace.Length + UInt160.Length + sizeof(uint)];
        keyNamespace.CopyTo(key);
        contractHash.GetSpan().CopyTo(key.AsSpan(keyNamespace.Length, UInt160.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(
            key.AsSpan(keyNamespace.Length + UInt160.Length, sizeof(uint)), chainId);
        return key;
    }

    /// <summary>Append a tag byte to a key prefix.</summary>
    public static byte[] AppendTag(ReadOnlySpan<byte> prefix, byte tag)
    {
        var result = new byte[prefix.Length + 1];
        prefix.CopyTo(result);
        result[^1] = tag;
        return result;
    }

    /// <summary>Encode a <c>prefix | nonce(8B LE)</c> key.</summary>
    public static byte[] BuildNonceKey(ReadOnlySpan<byte> noncePrefix, ulong nonce)
    {
        var key = new byte[noncePrefix.Length + sizeof(ulong)];
        noncePrefix.CopyTo(key);
        BinaryPrimitives.WriteUInt64LittleEndian(key.AsSpan(noncePrefix.Length), nonce);
        return key;
    }

    /// <summary>Decode a <c>prefix | nonce(8B LE)</c> key.</summary>
    public static ulong DecodeNonceKey(ReadOnlySpan<byte> key, ReadOnlySpan<byte> noncePrefix, string label)
    {
        if (key.Length != noncePrefix.Length + sizeof(ulong) || !key.StartsWith(noncePrefix))
            throw new InvalidDataException($"{label} nonce key has an invalid encoding");
        return BinaryPrimitives.ReadUInt64LittleEndian(key.Slice(noncePrefix.Length));
    }

    /// <summary>Load all persisted tracked nonces under <paramref name="noncePrefix"/> in ascending order.</summary>
    public IReadOnlyList<ulong> LoadTrackedNonces(ReadOnlySpan<byte> noncePrefix, string label)
    {
        ThrowIfDisposed();
        var prefix = noncePrefix.ToArray();
        return _store.EnumeratePrefix(prefix)
            .Select(pair => DecodeNonceKey(pair.Key, prefix, label))
            .OrderBy(static nonce => nonce)
            .ToArray();
    }

    /// <summary>Persist a nonce idempotently.</summary>
    public void TrackNonce(ReadOnlySpan<byte> noncePrefix, ulong nonce, byte encodingVersion = 1)
    {
        ThrowIfDisposed();
        _store.TryPut(BuildNonceKey(noncePrefix, nonce), new[] { encodingVersion });
    }

    /// <summary>Remove a tracked nonce.</summary>
    public void ForgetNonce(ReadOnlySpan<byte> noncePrefix, ulong nonce)
    {
        ThrowIfDisposed();
        _store.Delete(BuildNonceKey(noncePrefix, nonce));
    }

    /// <summary>
    /// Scan finalized L1 blocks up to <see cref="_maximumBlocksPerScan"/> and invoke
    /// <paramref name="onNotification"/> for every HALT execution notification emitted by
    /// <see cref="ContractHash"/>. Persists cursor progress after each completed block.
    /// </summary>
    public async ValueTask<int> ScanAsync(
        Func<string, bool> matchesEventName,
        Func<UInt256, string, JArray, CancellationToken, ValueTask> onNotification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matchesEventName);
        ArgumentNullException.ThrowIfNull(onNotification);
        ThrowIfDisposed();
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var cursor = ReadCursor();
            await VerifyResumeHashAsync(cursor, cancellationToken).ConfigureAwait(false);

            var blockCount = ParseUInt32(
                await _rpc.CallAsync("getblockcount", new JArray(), cancellationToken)
                    .ConfigureAwait(false),
                "getblockcount");
            if (blockCount <= _finalityDepth)
                return 0;

            var safeHeight = checked(blockCount - 1 - _finalityDepth);
            if (cursor.NextHeight > safeHeight)
                return 0;

            var scanned = 0;
            var nextHeight = cursor.NextHeight;
            var previousHash = cursor.LastHash;
            while (nextHeight <= safeHeight && scanned < _maximumBlocksPerScan)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var block = await ReadBlockAsync(nextHeight, cancellationToken).ConfigureAwait(false);
                if (previousHash is not null && !block.PreviousHash.Equals(previousHash))
                    throw new InvalidDataException(
                        $"L1 block {nextHeight} previous hash {block.PreviousHash} does not match durable cursor hash {previousHash}");

                await ProcessBlockTransactionsAsync(
                    block.TransactionHashes, matchesEventName, onNotification, cancellationToken).ConfigureAwait(false);

                nextHeight = checked(nextHeight + 1);
                WriteCursor(new ScannerCursor(nextHeight, block.Hash));
                previousHash = block.Hash;
                scanned++;
            }

            return scanned;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _scanGate.Wait();
        try
        {
            if (_ownsStore) _store.Dispose();
        }
        finally
        {
            _scanGate.Release();
            _scanGate.Dispose();
        }
    }

    /// <summary>Parse an unsigned 32-bit integer from a JSON number.</summary>
    public static uint ParseUInt32(JToken? token, string field)
    {
        if (token is not JNumber number)
            throw new InvalidDataException($"{field} returned a non-number");
        var value = number.AsNumber();
        if (!double.IsFinite(value)
            || value < uint.MinValue
            || value > uint.MaxValue
            || value != Math.Truncate(value))
            throw new InvalidDataException($"{field} returned a non-uint value");
        return (uint)value;
    }

    /// <summary>Parse a <see cref="UInt256"/> hex string from JSON.</summary>
    public static UInt256 ParseUInt256(JToken? token, string field)
    {
        if (token is not JString text)
            throw new InvalidDataException($"{field} returned a non-string hash");
        try
        {
            return UInt256.Parse(text.AsString());
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            throw new InvalidDataException($"{field} returned an invalid UInt256 hash", exception);
        }
    }

    /// <summary>Parse an unsigned 32-bit integer from a NeoVM stack item.</summary>
    public static uint ParseStackUInt32(JToken? token, string field)
    {
        var value = ParseStackInteger(token, field);
        if (value < uint.MinValue || value > uint.MaxValue)
            throw new InvalidDataException($"{field} is outside uint range");
        return (uint)value;
    }

    /// <summary>Parse an unsigned 64-bit integer from a NeoVM stack item.</summary>
    public static ulong ParseStackUInt64(JToken? token, string field)
    {
        var value = ParseStackInteger(token, field);
        if (value < ulong.MinValue || value > ulong.MaxValue)
            throw new InvalidDataException($"{field} is outside ulong range");
        return (ulong)value;
    }

    /// <summary>Parse a <see cref="BigInteger"/> from a NeoVM <c>Integer</c> stack item.</summary>
    public static BigInteger ParseStackInteger(JToken? token, string field)
    {
        if (token is not JObject item
            || !string.Equals(item["type"]?.AsString(), "Integer", StringComparison.Ordinal)
            || item["value"] is not JString value
            || !BigInteger.TryParse(
                value.AsString(),
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var parsed))
            throw new InvalidDataException($"{field} is not a canonical Integer stack item");
        return parsed;
    }

    /// <summary>Parse a 20-byte <see cref="UInt160"/> from a NeoVM byte-string/buffer stack item.</summary>
    public static UInt160 ParseStackUInt160(JToken? token, string field)
    {
        var bytes = ParseStackBytes(token, field);
        if (bytes.Length != UInt160.Length)
            throw new InvalidDataException($"{field} is not 20 bytes");
        return new UInt160(bytes);
    }

    /// <summary>Parse a 32-byte <see cref="UInt256"/> from a NeoVM byte-string/buffer stack item.</summary>
    public static UInt256 ParseStackUInt256(JToken? token, string field)
    {
        var bytes = ParseStackBytes(token, field);
        if (bytes.Length != UInt256.Length)
            throw new InvalidDataException($"{field} is not 32 bytes");
        return new UInt256(bytes);
    }

    /// <summary>Parse raw bytes from a NeoVM <c>ByteString</c> or <c>Buffer</c> stack item.</summary>
    public static byte[] ParseStackBytes(JToken? token, string field)
    {
        if (token is not JObject item
            || item["value"] is not JString value
            || item["type"]?.AsString() is not ("ByteString" or "Buffer"))
            throw new InvalidDataException($"{field} is not a canonical byte string");
        try
        {
            return Convert.FromBase64String(value.AsString());
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException($"{field} is not canonical base64", exception);
        }
    }

    private async ValueTask VerifyResumeHashAsync(
        ScannerCursor cursor,
        CancellationToken cancellationToken)
    {
        if (cursor.NextHeight == _startHeight || cursor.LastHash is null)
            return;
        var priorHeight = checked(cursor.NextHeight - 1);
        var actual = ParseUInt256(
            await _rpc.CallAsync(
                "getblockhash", new JArray { priorHeight }, cancellationToken)
                .ConfigureAwait(false),
            $"getblockhash({priorHeight})");
        if (!actual.Equals(cursor.LastHash))
            throw new InvalidDataException(
                $"L1 finalized history changed at height {priorHeight}: durable hash {cursor.LastHash}, RPC hash {actual}");
    }

    private async ValueTask<ScannedBlock> ReadBlockAsync(
        uint height,
        CancellationToken cancellationToken)
    {
        var result = await _rpc.CallAsync(
            "getblock", new JArray { height, true }, cancellationToken).ConfigureAwait(false);
        if (result is not JObject block)
            throw new InvalidDataException($"getblock({height}) returned a non-object");
        var actualHeight = ParseUInt32(block["index"], $"getblock({height}).index");
        if (actualHeight != height)
            throw new InvalidDataException(
                $"getblock({height}) returned block index {actualHeight}");
        var hash = ParseUInt256(block["hash"], $"getblock({height}).hash");
        var previousHash = ParseUInt256(
            block["previousblockhash"], $"getblock({height}).previousblockhash");
        if (block["tx"] is not JArray transactions)
            throw new InvalidDataException($"getblock({height}) returned no transaction array");
        var hashes = new List<UInt256>(transactions.Count);
        foreach (var token in transactions)
        {
            if (token is not JObject transaction)
                throw new InvalidDataException($"getblock({height}) returned a non-object transaction");
            hashes.Add(ParseUInt256(transaction["hash"], $"getblock({height}).tx.hash"));
        }
        return new ScannedBlock(hash, previousHash, hashes);
    }

    private async ValueTask ProcessBlockTransactionsAsync(
        IReadOnlyList<UInt256> transactionHashes,
        Func<string, bool> matchesEventName,
        Func<UInt256, string, JArray, CancellationToken, ValueTask> onNotification,
        CancellationToken cancellationToken)
    {
        if (transactionHashes.Count == 0)
            return;
        if (transactionHashes.Count == 1)
        {
            var result = await FetchApplicationLogAsync(transactionHashes[0], cancellationToken)
                .ConfigureAwait(false);
            await EmitMatchingNotificationsAsync(
                transactionHashes[0], result, matchesEventName, onNotification, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        const int maxConcurrency = 4;
        var logs = new JObject[transactionHashes.Count];
        using var throttle = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new Task[transactionHashes.Count];
        for (var i = 0; i < transactionHashes.Count; i++)
        {
            var index = i;
            var txHash = transactionHashes[i];
            tasks[i] = FetchBoundedAsync(txHash, index, logs, throttle, cancellationToken);
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);

        for (var i = 0; i < transactionHashes.Count; i++)
        {
            await EmitMatchingNotificationsAsync(
                transactionHashes[i], logs[i], matchesEventName, onNotification, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task FetchBoundedAsync(
        UInt256 transactionHash,
        int index,
        JObject[] logs,
        SemaphoreSlim throttle,
        CancellationToken cancellationToken)
    {
        await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            logs[index] = await FetchApplicationLogAsync(transactionHash, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            throttle.Release();
        }
    }

    private async ValueTask<JObject> FetchApplicationLogAsync(
        UInt256 transactionHash,
        CancellationToken cancellationToken)
    {
        var result = await _rpc.CallAsync(
            "getapplicationlog", new JArray { transactionHash.ToString() }, cancellationToken)
            .ConfigureAwait(false);
        if (result is not JObject log || log["executions"] is not JArray)
            throw new InvalidDataException(
                $"getapplicationlog({transactionHash}) returned no executions");
        return log;
    }

    private async ValueTask EmitMatchingNotificationsAsync(
        UInt256 transactionHash,
        JObject log,
        Func<string, bool> matchesEventName,
        Func<UInt256, string, JArray, CancellationToken, ValueTask> onNotification,
        CancellationToken cancellationToken)
    {
        var executions = (JArray)log["executions"]!;

        var expectedContract = _contractHash.ToString();
        foreach (var executionToken in executions)
        {
            if (executionToken is not JObject execution)
                throw new InvalidDataException(
                    $"getapplicationlog({transactionHash}) returned an invalid execution");
            if (!string.Equals(execution["vmstate"]?.AsString(), "HALT", StringComparison.Ordinal))
                continue;
            if (execution["notifications"] is not JArray notifications)
                continue;
            foreach (var notificationToken in notifications)
            {
                if (notificationToken is not JObject notification
                    || !string.Equals(
                        notification["contract"]?.AsString(),
                        expectedContract,
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                var eventName = notification["eventname"]?.AsString();
                if (string.IsNullOrEmpty(eventName) || !matchesEventName(eventName))
                    continue;
                if (notification["state"] is not JObject state
                    || !string.Equals(state["type"]?.AsString(), "Array", StringComparison.Ordinal)
                    || state["value"] is not JArray values)
                {
                    throw new InvalidDataException(
                        $"{eventName} in {transactionHash} has a non-canonical state payload");
                }

                await onNotification(transactionHash, eventName, values, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private ScannerCursor ReadCursor()
    {
        var bytes = _store.Get(_cursorKey);
        if (bytes is null)
            return new ScannerCursor(_startHeight, null);
        if (bytes.Length != CursorLength || bytes[0] != CursorEncodingVersion)
            throw new InvalidDataException($"{_cursorLabel} cursor has an unsupported encoding");
        var nextHeight = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(1, sizeof(uint)));
        if (nextHeight < _startHeight)
            throw new InvalidDataException(
                $"{_cursorLabel} cursor {nextHeight} precedes configured start height {_startHeight}");
        return new ScannerCursor(nextHeight, new UInt256(bytes.AsSpan(1 + sizeof(uint), UInt256.Length)));
    }

    private void WriteCursor(ScannerCursor cursor)
    {
        if (cursor.LastHash is null)
            throw new InvalidOperationException($"committed {_cursorLabel} cursor requires a block hash");
        Span<byte> encoded = stackalloc byte[CursorLength];
        encoded[0] = CursorEncodingVersion;
        BinaryPrimitives.WriteUInt32LittleEndian(encoded.Slice(1, sizeof(uint)), cursor.NextHeight);
        cursor.LastHash.GetSpan().CopyTo(encoded.Slice(1 + sizeof(uint), UInt256.Length));
        _store.Put(_cursorKey, encoded);
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private sealed record ScannerCursor(uint NextHeight, UInt256? LastHash);

    private sealed record ScannedBlock(
        UInt256 Hash,
        UInt256 PreviousHash,
        IReadOnlyList<UInt256> TransactionHashes);
}
