using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Neo;
using Neo.L2;
using Neo.L2.Sdk;
using Neo.L2.Settlement.Rpc;
using Neo.L2.State;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>
/// <c>neo-bridge withdraw</c> emits the canonical
/// <c>SharedBridge.FinalizeWithdrawalWithProof</c> invocation script, automatically
/// fetching the per-leaf Merkle proof from the L2 RPC endpoint.
/// </summary>
internal static class WithdrawCommand
{
    public static async Task<int> RunAsync(string[] args, HttpClient? httpClient = null)
    {
        if (!Args.ValidateValueOptions(args, "--bridge", "--chain-id", "--batch", "--leaf-index",
                "--emitting-contract", "--l2-sender", "--l2-asset", "--withdrawal-nonce", "--asset",
                "--recipient", "--amount", "--proof-endpoint", "--leaf", "--withdrawal-root",
                "--l1-rpc", "--l1-expected-network")
            || !Args.TryGetWithdrawalRoot(args, out var expectedRoot)) return 1;
        Uri? l1 = null;
        uint? network = null;
        if (Args.Get(args, "--l1-rpc") is not null || Args.Get(args, "--l1-expected-network") is not null)
        {
            var endpoint = Args.RequireString(args, "--l1-rpc");
            network = Args.RequireUInt(args, "--l1-expected-network");
            if (endpoint is null || network is null) return 1;
            l1 = Args.ParseEndpoint(endpoint);
            if (l1 is null) return 1;
        }
        var bridge = Args.RequireUInt160(args, "--bridge");
        var chainId = Args.RequireUInt(args, "--chain-id");
        var batch = Args.RequireULong(args, "--batch");
        ulong? suppliedIndex = null;
        if (Args.Get(args, "--leaf-index") is not null)
        {
            suppliedIndex = Args.RequireULong(args, "--leaf-index");
            if (suppliedIndex is null) return 1;
            if (suppliedIndex > int.MaxValue)
            {
                Console.Error.WriteLine("--leaf-index exceeds the canonical proof index range.");
                return 1;
            }
        }
        var emittingContract = Args.RequireUInt160(args, "--emitting-contract");
        var l2Sender = Args.RequireUInt160(args, "--l2-sender");
        var l2Asset = Args.RequireUInt160(args, "--l2-asset");
        var withdrawalNonce = Args.RequireULong(args, "--withdrawal-nonce");
        var asset = Args.RequireUInt160(args, "--asset");
        var recipient = Args.RequireUInt160(args, "--recipient");
        var amount = Args.RequireBigInteger(args, "--amount");
        var proofEndpoint = Args.RequireString(args, "--proof-endpoint");
        if (bridge is null || chainId is null || batch is null
            || emittingContract is null || l2Sender is null || l2Asset is null || withdrawalNonce is null
            || asset is null || recipient is null || amount is null || proofEndpoint is null) return 1;

        var request = new WithdrawalRequest
        {
            ChainId = chainId.Value,
            EmittingContract = emittingContract,
            L2Sender = l2Sender,
            L1Recipient = recipient,
            L2Asset = l2Asset,
            L1Asset = asset,
            Amount = amount.Value,
            Nonce = withdrawalNonce.Value,
        };
        UInt256 leaf;
        try
        {
            leaf = InvocationBuilder.ValidateWithdrawal(bridge, batch.Value, request);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        if (Args.Get(args, "--leaf") is not null)
        {
            var suppliedLeaf = Args.RequireUInt256(args, "--leaf");
            if (suppliedLeaf is null) return 1;
            if (suppliedLeaf != leaf)
            {
                Console.Error.WriteLine($"--leaf does not match the supplied withdrawal fields. Computed {leaf}.");
                return 1;
            }
        }

        using var client = Args.CreateClient(proofEndpoint, chainId.Value, httpClient);
        if (client is null) return 1;
        MerkleProof proof;
        UInt256? root;
        try
        {
            (proof, root, _) = await WithdrawalProofReader.ReadAsync(client, leaf, batch, expectedRoot, requireFinalized: true);
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (L2RpcException ex)
        {
            Console.Error.WriteLine($"L2 RPC failure ({ex.GetType().Name}) {ex.Message}");
            return 3;
        }
        var leafIndex = (ulong)proof.LeafIndex;
        if (suppliedIndex is not null && suppliedIndex != leafIndex)
        {
            Console.Error.WriteLine($"Proof index {leafIndex} does not match --leaf-index {suppliedIndex}.");
            return 2;
        }

        var script = InvocationBuilder.BuildFinalizeWithdrawalWithProof(
            bridge, chainId.Value, batch.Value, leaf, proof.Siblings, leafIndex,
            emittingContract, l2Sender, l2Asset, withdrawalNonce.Value,
            asset, recipient, amount.Value);

        if (l1 is not null && network is { } expectedNetwork)
        {
            try
            {
                using var rpc = new JsonRpcClient(l1, httpClient);
                await RpcTransactionSender.SimulateUnsignedAsync(rpc, expectedNetwork, script);
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonRpcException or HttpRequestException or OperationCanceledException)
            {
                Console.Error.WriteLine($"L1 simulation failed. {ex.Message}");
                return 3;
            }
        }

        Console.WriteLine($"# canonical SharedBridge.FinalizeWithdrawalWithProof invocation");
        Console.WriteLine($"#   bridge      = {bridge}");
        Console.WriteLine($"#   chainId     = {chainId}");
        Console.WriteLine($"#   batch       = {batch}");
        Console.WriteLine($"#   leaf        = {leaf}");
        Console.WriteLine($"#   leafIndex   = {leafIndex}");
        Console.WriteLine($"#   emitting    = {emittingContract}");
        Console.WriteLine($"#   l2Sender    = {l2Sender}");
        Console.WriteLine($"#   l2Asset     = {l2Asset}");
        Console.WriteLine($"#   withdrawNonce = {withdrawalNonce}");
        Console.WriteLine($"#   asset       = {asset}");
        Console.WriteLine($"#   recipient   = {recipient}");
        Console.WriteLine($"#   amount      = {amount}");
        Console.WriteLine($"#   Merkle depth = {proof.Siblings.Count}");
        Console.WriteLine($"#   withdrawalRoot = {root}");
        Console.WriteLine("# L2 RPC reports Finalized. Verified Merkle inclusion for this batch.");
        Console.WriteLine(expectedRoot is null
            ? "# Check the printed root against the finalized L1 commitment before signing."
            : "# The batch root matches --withdrawal-root.");
        Console.WriteLine(l1 is null
            ? "# L1 execution was not simulated. Supply --l1-rpc and --l1-expected-network to check it."
            : $"# Unsigned L1 simulation halted successfully on network {network}. No transaction was submitted.");
        Program.PrintScript(script);
        return 0;
    }
}
