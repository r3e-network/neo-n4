using Neo.Json;
using Neo.L2;
using Neo.L2.Settlement.Rpc;

namespace Neo.Plugins.L2DA;

/// <summary>
/// <see cref="IDAWriter"/> implementation that publishes batch payloads to an L1 contract
/// via JSON-RPC <c>sendrawtransaction</c>. Used when <c>DAMode.L1</c> is selected — the
/// L2 batch's <c>daCommitment</c> becomes the Hash256 of the published payload, and the
/// pointer carries the L1 transaction hash for off-chain re-fetch.
/// </summary>
/// <remarks>
/// Same shape as <see cref="RpcSettlementClient"/>: takes a <see cref="JsonRpcClient"/>,
/// a target contract hash, and a sign-and-send delegate so the operator can plug in their
/// own wallet (NEP-6, Ledger, etc.) without forcing a particular signer dependency on
/// this library. The DA target contract is operator-supplied — typically a thin wrapper
/// that records (chainId, batchNumber, commitment, pointer) on L1; an obvious candidate
/// is a method on <c>NeoHub.DARegistry</c> or a sibling contract that emits a
/// "blob published" event.
/// <para>
/// See doc.md §12.1. This adapter is not by itself an <see cref="IProductionDAWriter"/>:
/// production composition additionally requires an independently operated L1 reader that
/// retrieves and verifies the signed transaction payload.
/// </para>
/// </remarks>
public sealed class JsonRpcL1DAWriter : IDAWriter, IDisposable
{
    /// <summary>
    /// Sign-and-send a transaction calling <paramref name="daContractHash"/> with the publish
    /// payload, returning the <c>sendrawtransaction</c> tx hash. Mirrors
    /// <see cref="RpcSettlementClient.SignAndSendAsync"/> so a single signing pipeline can
    /// serve both settlement submission + DA publishing.
    /// </summary>
    public delegate ValueTask<UInt256> SignAndSendAsync(
        UInt160 daContractHash,
        DAPublishRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Confirm that the signed publish transaction was included and return non-empty,
    /// independently verifiable confirmation metadata.
    /// </summary>
    public delegate ValueTask<ReadOnlyMemory<byte>> ConfirmTransactionAsync(
        UInt256 transactionHash,
        DAPublishRequest request,
        CancellationToken cancellationToken);

    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _daContractHash;
    private readonly SignAndSendAsync _signAndSend;
    private readonly ConfirmTransactionAsync _confirmTransaction;
    private readonly string _isAvailableRpcMethod;
    private readonly bool _ownsRpc;
    private int _disposed;

    /// <summary>Construct.</summary>
    /// <param name="rpc">Connected JSON-RPC client to L1.</param>
    /// <param name="daContractHash">L1 contract that records DA publishes for this L2.</param>
    /// <param name="signAndSend">Operator-supplied callback that builds + signs + sends the
    /// publish transaction; returns the resulting tx hash.</param>
    /// <param name="confirmTransaction">Operator-supplied confirmation callback that returns
    /// non-empty inclusion/proof metadata after the signed transaction is confirmed.</param>
    /// <param name="isAvailableRpcMethod">L1 contract method name to call (read-only) to
    /// confirm a previously-published commitment is still queryable. Defaults to
    /// <c>"isAvailable"</c>; operators with a different DA contract can override.</param>
    /// <param name="ownsRpc">Whether disposing this writer disposes <paramref name="rpc"/>.</param>
    public JsonRpcL1DAWriter(
        JsonRpcClient rpc,
        UInt160 daContractHash,
        SignAndSendAsync signAndSend,
        ConfirmTransactionAsync confirmTransaction,
        string isAvailableRpcMethod = "isAvailable",
        bool ownsRpc = false)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(daContractHash);
        if (daContractHash.Equals(UInt160.Zero))
            throw new ArgumentException("daContractHash must be non-zero", nameof(daContractHash));
        ArgumentNullException.ThrowIfNull(signAndSend);
        ArgumentNullException.ThrowIfNull(confirmTransaction);
        ArgumentException.ThrowIfNullOrEmpty(isAvailableRpcMethod);
        _rpc = rpc;
        _daContractHash = daContractHash;
        _signAndSend = signAndSend;
        _confirmTransaction = confirmTransaction;
        _isAvailableRpcMethod = isAvailableRpcMethod;
        _ownsRpc = ownsRpc;
    }

    /// <inheritdoc />
    public DAMode Mode => DAMode.L1;

    /// <inheritdoc />
    public DAReceiptKind ReceiptKind => DAReceiptKind.L1Transaction;

    /// <inheritdoc />
    public async ValueTask<DAReceipt> PublishAsync(DAPublishRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Same defensive cap as RpcSettlementClient: a buggy delegate that returns a null
        // tx hash would otherwise propagate as a deep NRE. Surface it here.
        var txHash = await _signAndSend(_daContractHash, request, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "JsonRpcL1DAWriter.SignAndSendAsync delegate returned null tx hash");
        var evidence = await _confirmTransaction(txHash, request, cancellationToken).ConfigureAwait(false);
        if (evidence.IsEmpty)
            throw new InvalidOperationException(
                "JsonRpcL1DAWriter confirmation delegate returned empty transaction evidence");

        // Commitment = canonical Hash256 of the published payload — same convention as
        // InMemoryDAWriter / NeoFsLikeDAWriter so the off-chain audit
        // (DAAvailabilityCheck) can compare against the L2BatchCommitment.DACommitment
        // unchanged across DA tiers.
        var commitment = new UInt256(Neo.Cryptography.Crypto.Hash256(request.Payload.Span));

        // Pointer = the L1 tx hash, so off-chain consumers can fetch the original payload
        // via getrawtransaction. 32 bytes; preserves UInt256.GetSpan() round-trip.
        var pointer = txHash.GetSpan().ToArray().AsMemory();

        return new DAReceipt
        {
            Commitment = commitment,
            Pointer = pointer,
            Evidence = evidence.ToArray(),
            Kind = ReceiptKind,
            Layer = DAMode.L1,
        };
    }

    /// <inheritdoc />
    public async ValueTask<bool> IsAvailableAsync(DAReceipt receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(receipt.Commitment);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (!receipt.HasRequiredMetadata(Mode, ReceiptKind)
            || receipt.Pointer.Length != UInt256.Length)
        {
            Logs.RuntimeLogger.Warning(
                "JsonRpcL1DAWriter cannot probe availability: the receipt does not match this writer "
                + "(mode/kind metadata or pointer length) — it was likely published by a different DA writer");
            return false;
        }

        var paramsArray = new JArray
        {
            _daContractHash.ToString(),
            _isAvailableRpcMethod,
            BuildIsAvailableParams(receipt.Commitment),
        };
        var result = await _rpc.CallAsync("invokefunction", paramsArray, cancellationToken).ConfigureAwait(false);
        if (result is not JObject obj)
        {
            Logs.RuntimeLogger.Warning(
                "JsonRpcL1DAWriter isAvailable probe returned a non-object response from {Contract}.{Method} "
                + "— the method may not exist on the target DA contract",
                _daContractHash.ToString(), _isAvailableRpcMethod);
            return false;
        }

        var state = obj["state"]?.AsString();
        if (state != "HALT")
        {
            Logs.RuntimeLogger.Warning(
                "JsonRpcL1DAWriter isAvailable probe FAULTed (state={State}) on {Contract}.{Method} — "
                + "the DA contract itself rejected the invocation; this is a contract fault, not data unavailability",
                state ?? "<null>", _daContractHash.ToString(), _isAvailableRpcMethod);
            return false;
        }

        if (obj["stack"] is not JArray stack || stack.Count == 0)
        {
            Logs.RuntimeLogger.Warning(
                "JsonRpcL1DAWriter isAvailable probe returned no stack result from {Contract}.{Method} "
                + "— unexpected response shape",
                _daContractHash.ToString(), _isAvailableRpcMethod);
            return false;
        }
        if (stack[0] is not JObject stackObj || stackObj["type"]?.AsString() != "Boolean")
        {
            Logs.RuntimeLogger.Warning(
                "JsonRpcL1DAWriter isAvailable probe returned a non-Boolean stack item from {Contract}.{Method} "
                + "— the contract does not implement the documented Boolean return",
                _daContractHash.ToString(), _isAvailableRpcMethod);
            return false;
        }
        try
        {
            return RpcContractReader.ParseBoolean(stackObj);
        }
        catch (InvalidOperationException)
        {
            Logs.RuntimeLogger.Warning(
                "JsonRpcL1DAWriter isAvailable probe returned an invalid Boolean value from {Contract}.{Method}",
                _daContractHash.ToString(), _isAvailableRpcMethod);
            return false;
        }
    }

    private static JArray BuildIsAvailableParams(UInt256 commitment)
    {
        var arr = new JArray();
        var entry = new JObject();
        entry["type"] = "Hash256";
        entry["value"] = commitment.ToString();
        arr.Add(entry);
        return arr;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_ownsRpc) _rpc.Dispose();
    }
}
