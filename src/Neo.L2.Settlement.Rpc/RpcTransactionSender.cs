using System.Globalization;
using System.Security.Cryptography;
using Neo.Extensions.IO;
using Neo.Json;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;

namespace Neo.L2.Settlement.Rpc;

/// <summary>Configuration for signed Neo invocation transactions.</summary>
/// <remarks>See doc.md §14.2 (production operator transactions).</remarks>
public sealed record RpcTransactionSenderOptions
{
    /// <summary>Required Neo network magic. A mismatched RPC endpoint is rejected.</summary>
    public required uint ExpectedNetwork { get; init; }

    /// <summary>Number of blocks for which the transaction remains valid.</summary>
    public uint ValidUntilBlockDelta { get; init; } = 100;

    /// <summary>Additional system-fee margin in basis points.</summary>
    public uint SystemFeeMarginBasisPoints { get; init; } = 2_000;

    /// <summary>Minimum additional system-fee margin in datoshi.</summary>
    public long MinimumSystemFeeMargin { get; init; } = 100_000;

    /// <summary>Maximum allowed preflight SystemFee in datoshi (default 50 GAS).</summary>
    public long MaxSystemFee { get; init; } = 50L * 100_000_000L;

    /// <summary>Maximum allowed calculated NetworkFee in datoshi (default 5 GAS).</summary>
    public long MaxNetworkFee { get; init; } = 5L * 100_000_000L;

    /// <summary>Maximum time to wait for an application log.</summary>
    public TimeSpan ConfirmationTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Polling interval while waiting for an application log.</summary>
    public TimeSpan ConfirmationPollInterval { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>Confirmed execution result for a signed Neo transaction.</summary>
/// <remarks>See doc.md §14.2 (operator transaction evidence).</remarks>
public sealed record RpcTransactionReceipt(
    UInt256 TransactionHash,
    string VmState,
    string? Exception,
    long SystemFee,
    long NetworkFee);

/// <summary>
/// Builds, preflights, signs, broadcasts, and confirms Neo invocation transactions over JSON-RPC.
/// </summary>
/// <remarks>
/// See doc.md §14.2. The signer boundary supports local wallets and remote HSM/KMS adapters,
/// while all fee calculation and confirmation behavior remains canonical and shared.
/// </remarks>
public sealed class RpcTransactionSender
{
    private readonly JsonRpcClient _rpc;
    private readonly INeoTransactionSigner _signer;
    private readonly RpcTransactionSenderOptions _options;
    private readonly UInt160 _account;
    private readonly WitnessScope _scope;

    /// <summary>Constructs a transaction sender.</summary>
    public RpcTransactionSender(
        JsonRpcClient rpc,
        INeoTransactionSigner signer,
        RpcTransactionSenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ValidUntilBlockDelta == 0)
            throw new ArgumentOutOfRangeException(nameof(options), "ValidUntilBlockDelta must be positive.");
        if (options.SystemFeeMarginBasisPoints > 100_000)
            throw new ArgumentOutOfRangeException(nameof(options), "SystemFeeMarginBasisPoints must not exceed 100000.");
        if (options.MinimumSystemFeeMargin < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MinimumSystemFeeMargin must not be negative.");
        // Validate timer limits before broadcasting. CancelAfter and Task.Delay
        // cannot schedule timers beyond UInt32.MaxValue - 1 milliseconds.
        var maxDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
        if (options.ConfirmationTimeout <= TimeSpan.Zero || options.ConfirmationTimeout > maxDelay)
            throw new ArgumentOutOfRangeException(nameof(options), $"ConfirmationTimeout must be positive and at most {maxDelay}.");
        if (options.ConfirmationPollInterval <= TimeSpan.Zero || options.ConfirmationPollInterval > maxDelay)
            throw new ArgumentOutOfRangeException(nameof(options), $"ConfirmationPollInterval must be positive and at most {maxDelay}.");
        if (options.MaxSystemFee <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxSystemFee must be positive.");
        if (options.MaxNetworkFee <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxNetworkFee must be positive.");
        _rpc = rpc;
        _signer = signer;
        _account = signer.Account;
        _scope = signer.Scope;
        _options = options;
    }

    /// <summary>Preflights and signs an invocation without broadcasting it.</summary>
    public async ValueTask<Transaction> BuildSignedInvocationAsync(
        ReadOnlyMemory<byte> script,
        CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareInvocationAsync(script, cancellationToken).ConfigureAwait(false);
        return await prepared.SignAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One invocation with a fixed script, signer, network and fee estimate.</summary>
    /// <remarks>See doc.md §14.2. Keep the sender and signer alive through signing.</remarks>
    public sealed class PreparedInvocation
    {
        private Func<CancellationToken, ValueTask<Transaction>>? _sign;

        internal PreparedInvocation(Func<CancellationToken, ValueTask<Transaction>> sign) => _sign = sign;

        /// <summary>Signs once. Repeat preflight after a failed or cancelled signing attempt.</summary>
        public ValueTask<Transaction> SignAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sign = Interlocked.Exchange(ref _sign, null)
                ?? throw new InvalidOperationException("Invocation already consumed. Repeat preflight.");
            return sign(cancellationToken);
        }
    }

    /// <summary>Simulate and estimate fees without signing, so all chains can preflight before signing starts.</summary>
    public async ValueTask<PreparedInvocation> PrepareInvocationAsync(
        ReadOnlyMemory<byte> script,
        CancellationToken cancellationToken = default)
    {
        if (script.IsEmpty) throw new ArgumentException("Invocation script must not be empty.", nameof(script));

        cancellationToken.ThrowIfCancellationRequested();
        // ReadOnlyMemory can still reference a buffer the caller reuses during RPC.
        var invocation = script.ToArray();
        var network = await GetNetworkAsync(cancellationToken).ConfigureAwait(false);
        var invoke = await InvokeScriptAsync(invocation, cancellationToken).ConfigureAwait(false);
        var systemFee = AddSystemFeeMargin(NeoGas.ParseRpcValue(GetRequiredString(invoke, "gasconsumed")));
        if (systemFee > _options.MaxSystemFee)
            throw new InvalidOperationException(
                $"Calculated system fee {systemFee} datoshi exceeds MaxSystemFee ceiling {_options.MaxSystemFee}");
        var blockCount = await GetBlockCountAsync(cancellationToken).ConfigureAwait(false);

        var transaction = new Transaction
        {
            Version = 0,
            Nonce = RandomNonce(),
            SystemFee = systemFee,
            NetworkFee = 0,
            ValidUntilBlock = checked(blockCount + _options.ValidUntilBlockDelta),
            Signers =
            [
                new Signer
                {
                    Account = _account,
                    Scopes = _scope,
                },
            ],
            Attributes = [],
            Script = invocation,
            Witnesses = [_signer.CreatePlaceholderWitness()],
        };

        ValidateWitness(transaction.Witnesses[0]);
        var placeholderLength = transaction.Witnesses[0].InvocationScript.Length;
        transaction.NetworkFee = await CalculateNetworkFeeAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (transaction.NetworkFee > _options.MaxNetworkFee)
            throw new InvalidOperationException(
                $"Calculated network fee {transaction.NetworkFee} datoshi exceeds MaxNetworkFee ceiling {_options.MaxNetworkFee}");
        var expectedHash = transaction.Hash;
        return new PreparedInvocation(ct => SignPreparedAsync(transaction, network, expectedHash, placeholderLength, ct));
    }

    private async ValueTask<Transaction> SignPreparedAsync(
        Transaction transaction, uint network, UInt256 expectedHash, int placeholderLength, CancellationToken cancellationToken)
    {
        var signed = await _signer.SignAsync(transaction, network, cancellationToken).ConfigureAwait(false);
        ValidateWitness(signed);
        if (signed.InvocationScript.Length != placeholderLength)
            throw new InvalidOperationException("Signer invocation length differs from the fee-estimation witness.");
        // Recompute from the unsigned fields. A signer can change a nested array
        // without invalidating Transaction.Hash's cached value.
        if (transaction.CalculateHash() != expectedHash)
            throw new InvalidOperationException("Signer changed the transaction after fee estimation.");
        transaction.Witnesses = [signed];
        return transaction;
    }

    /// <summary>Broadcasts a signed transaction and waits for its application log.</summary>
    public async ValueTask<RpcTransactionReceipt> BroadcastAndWaitAsync(
        Transaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.Witnesses is not { Length: 1 })
            throw new ArgumentException("Transaction must contain exactly one witness.", nameof(transaction));
        if (transaction.Signers is null
            || transaction.Signers.Length != 1
            || transaction.Signers[0].Account != _account
            || transaction.Signers[0].Scopes != _scope)
        {
            throw new ArgumentException(
                "Transaction must contain exactly the configured account signer and scope.",
                nameof(transaction));
        }
        ValidateWitness(transaction.Witnesses[0]);
        cancellationToken.ThrowIfCancellationRequested();
        // Keep the submitted bytes, receipt fees and confirmation key from the
        // same snapshot, even if the caller reuses the transaction object.
        var payload = Convert.ToBase64String(transaction.ToArray());
        var hash = transaction.Hash;
        var systemFee = transaction.SystemFee;
        var networkFee = transaction.NetworkFee;
        await GetNetworkAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var result = await _rpc.CallAsync(
                "sendrawtransaction",
                new JArray { payload },
                cancellationToken).ConfigureAwait(false);
            ValidateBroadcastResult(result, hash);
        }
        catch (JsonRpcException exception) when (IsAlreadyKnownTransaction(exception))
        {
        }

        var execution = await WaitForApplicationLogAsync(hash, cancellationToken).ConfigureAwait(false);
        var receipt = new RpcTransactionReceipt(
            hash,
            execution.VmState,
            execution.Exception,
            systemFee,
            networkFee);
        if (!string.Equals(receipt.VmState, "HALT", StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"transaction {receipt.TransactionHash} faulted: {receipt.Exception ?? "unknown VM fault"}");
        return receipt;
    }

    /// <summary>Builds, signs, broadcasts, and confirms an invocation transaction.</summary>
    public async ValueTask<RpcTransactionReceipt> SendInvocationAsync(
        ReadOnlyMemory<byte> script,
        CancellationToken cancellationToken = default)
    {
        var transaction = await BuildSignedInvocationAsync(script, cancellationToken).ConfigureAwait(false);
        return await BroadcastAndWaitAsync(transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Run the exact script through the expected network's invokescript RPC without a signer
    /// or submission. Intended for permissionless calls such as §15.3 withdrawal claims.
    /// </summary>
    public static async ValueTask SimulateUnsignedAsync(JsonRpcClient rpc, uint expectedNetwork,
        ReadOnlyMemory<byte> script, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        if (script.IsEmpty) throw new ArgumentException("Invocation script must not be empty.", nameof(script));
        cancellationToken.ThrowIfCancellationRequested();
        var encoded = Convert.ToBase64String(script.Span);
        await GetNetworkAsync(rpc, expectedNetwork, cancellationToken).ConfigureAwait(false);
        var result = await rpc.CallAsync("invokescript", new JArray { encoded }, cancellationToken).ConfigureAwait(false);
        var invoke = RequireHalt(result);
        if (invoke["script"] is not JString echoed || echoed.AsString() != encoded)
            throw new InvalidOperationException("invokescript did not return the submitted script.");
        if (invoke["exception"] is not null)
            throw new InvalidOperationException("invokescript reported an exception despite HALT.");
    }

    private ValueTask<uint> GetNetworkAsync(CancellationToken cancellationToken) =>
        GetNetworkAsync(_rpc, _options.ExpectedNetwork, cancellationToken);

    private static async ValueTask<uint> GetNetworkAsync(JsonRpcClient rpc, uint expectedNetwork,
        CancellationToken cancellationToken)
    {
        var result = await rpc.CallAsync("getversion", new JArray(), cancellationToken).ConfigureAwait(false);
        if (result is not JObject version || version["protocol"] is not JObject protocol)
            throw new InvalidOperationException("getversion returned no protocol object");
        var network = ParseUInt32(protocol["network"], "getversion.protocol.network");
        if (network != expectedNetwork)
            throw new InvalidOperationException(
                $"RPC network mismatch: expected {expectedNetwork}, endpoint reports {network}");
        return network;
    }

    private async ValueTask<JObject> InvokeScriptAsync(
        ReadOnlyMemory<byte> script,
        CancellationToken cancellationToken)
    {
        var signer = new JObject();
        signer["account"] = _account.ToString();
        signer["scopes"] = _scope.ToString();
        var result = await _rpc.CallAsync(
            "invokescript",
            new JArray
            {
                Convert.ToBase64String(script.Span),
                new JArray { signer },
            },
            cancellationToken).ConfigureAwait(false);
        return RequireHalt(result);
    }

    private static JObject RequireHalt(JToken? result)
    {
        if (result is not JObject invoke)
            throw new InvalidOperationException("invokescript returned non-object");
        var state = GetRequiredString(invoke, "state");
        if (!string.Equals(state, "HALT", StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"transaction preflight faulted: {invoke["exception"]?.AsString() ?? "unknown VM fault"}");
        return invoke;
    }

    private async ValueTask<uint> GetBlockCountAsync(CancellationToken cancellationToken)
    {
        var result = await _rpc.CallAsync("getblockcount", new JArray(), cancellationToken).ConfigureAwait(false);
        return ParseUInt32(result, "getblockcount");
    }

    private async ValueTask<long> CalculateNetworkFeeAsync(
        Transaction transaction,
        CancellationToken cancellationToken)
    {
        var result = await _rpc.CallAsync(
            "calculatenetworkfee",
            new JArray { Convert.ToBase64String(transaction.ToArray()) },
            cancellationToken).ConfigureAwait(false);
        if (result is not JObject fee)
            throw new InvalidOperationException("calculatenetworkfee returned non-object");
        var value = GetRequiredString(fee, "networkfee");
        var parsed = NeoGas.ParseRpcValue(value);
        if (parsed < 0) throw new InvalidOperationException("calculatenetworkfee returned a negative fee");
        return parsed;
    }

    private async ValueTask<(string VmState, string? Exception)> WaitForApplicationLogAsync(
        UInt256 transactionHash,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.ConfirmationTimeout);
        var token = deadline.Token;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                JToken? result;
                try
                {
                    result = await _rpc.CallAsync(
                        "getapplicationlog", new JArray { transactionHash.ToString() }, token).ConfigureAwait(false);
                }
                catch (JsonRpcException ex) when (IsPendingTransaction(ex))
                {
                    await Task.Delay(_options.ConfirmationPollInterval, token).ConfigureAwait(false);
                    continue;
                }
                token.ThrowIfCancellationRequested();
                return ParseApplicationLog(result, transactionHash);
            }
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"timed out waiting for application log for {transactionHash}", ex);
        }
    }

    // Broadcast confirmation and restart reconciliation must interpret the
    // same application log identically. Missing VM states are inconclusive.
    internal static (string VmState, string? Exception) ParseApplicationLog(JToken? result, UInt256 transactionHash)
    {
        if (result is not JObject log || log["executions"] is not JArray executions || executions.Count == 0)
            throw new InvalidOperationException("getapplicationlog returned no executions");
        if (log.ContainsProperty("txid") && (log["txid"] is not JString id ||
            !UInt256.TryParse(id.AsString(), out var hash) || hash != transactionHash))
            throw new InvalidOperationException($"getapplicationlog returned a different txid for {transactionHash}");

        var faulted = false;
        string? reason = null;
        foreach (var item in executions)
        {
            if (item is not JObject execution || execution["vmstate"] is not JString state)
                throw new InvalidOperationException("getapplicationlog returned an execution without vmstate");
            if (string.Equals(state.AsString(), "HALT", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(state.AsString(), "FAULT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"getapplicationlog returned an unexpected vmstate for {transactionHash}");
            faulted = true;
            reason ??= execution["exception"]?.AsString();
        }
        return faulted ? ("FAULT", reason) : ("HALT", null);
    }

    private static bool IsPendingTransaction(JsonRpcException exception)
    {
        return exception.Code is -100 or -105
            || exception.Message.Contains("Unknown transaction", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("not found", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAlreadyKnownTransaction(JsonRpcException exception)
    {
        return exception.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("already in pool", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("already known", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("already on chain", StringComparison.OrdinalIgnoreCase);
    }

    private void ValidateWitness(Witness witness)
    {
        ArgumentNullException.ThrowIfNull(witness);
        if (witness.VerificationScript.IsEmpty)
            throw new InvalidOperationException("Signer returned an empty verification script.");
        var account = witness.VerificationScript.Span.ToScriptHash();
        if (account != _account)
            throw new InvalidOperationException(
                $"Signer witness account {account} does not match configured account {_account}.");
    }

    private long AddSystemFeeMargin(long fee)
    {
        if (fee < 0) throw new InvalidOperationException("invokescript returned a negative gas value");
        var proportional = checked(fee * _options.SystemFeeMarginBasisPoints / 10_000L);
        return checked(fee + Math.Max(proportional, _options.MinimumSystemFeeMargin));
    }

    private static uint ParseUInt32(JToken? token, string name)
    {
        if (token is JNumber number)
        {
            var raw = number.AsNumber();
            if (!double.IsFinite(raw) || raw < uint.MinValue || raw > uint.MaxValue || raw != Math.Truncate(raw))
                throw new InvalidOperationException($"{name} returned a non-uint value");
            return (uint)raw;
        }
        if (token is JString text && uint.TryParse(text.AsString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new InvalidOperationException($"{name} returned a non-uint value");
    }

    private static string GetRequiredString(JObject value, string property)
    {
        return value[property]?.AsString()
            ?? throw new InvalidOperationException($"RPC response is missing '{property}'");
    }

    private static uint RandomNonce()
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        RandomNumberGenerator.Fill(bytes);
        return BitConverter.ToUInt32(bytes);
    }

    /// <summary>
    /// Accept boolean true, a bare hash string, or Neo RpcServer's
    /// <c>{"hash":"&lt;UInt256&gt;"}</c> object (see <c>RpcServer.Node.SendRawTransaction</c>).
    /// </summary>
    internal static void ValidateBroadcastResult(JToken? result, UInt256 expectedHash)
    {
        if (result is JBoolean accepted)
        {
            if (!accepted.AsBoolean())
                throw new InvalidOperationException($"sendrawtransaction returned false for {expectedHash}");
            return;
        }
        if (result is JString hashText
            && UInt256.TryParse(hashText.AsString(), out var returnedHash)
            && returnedHash is not null
            && returnedHash == expectedHash)
        {
            return;
        }
        if (result is JObject relay)
        {
            var hashTextFromObject = relay["hash"]?.AsString();
            if (!string.IsNullOrWhiteSpace(hashTextFromObject)
                && UInt256.TryParse(hashTextFromObject, out var objectHash)
                && objectHash is not null
                && objectHash == expectedHash)
            {
                return;
            }
        }
        throw new InvalidOperationException(
            $"sendrawtransaction returned an unexpected result for {expectedHash}");
    }
}
