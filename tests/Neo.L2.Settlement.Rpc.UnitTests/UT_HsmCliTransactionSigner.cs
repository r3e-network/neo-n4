using System.Text.Json;
using Neo.Cryptography.ECC;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;

namespace Neo.L2.Settlement.Rpc.UnitTests;

[TestClass]
public class UT_HsmCliTransactionSigner
{
    private static byte[] ValidPubKey()
    {
        var priv = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        return (ECCurve.Secp256r1.G * priv).EncodePoint(true);
    }

    [TestMethod]
    public void Constructor_ValidatesInputs()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() =>
            new HsmCliTransactionSigner((string)null!, null, ValidPubKey()));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new HsmCliTransactionSigner(string.Empty, null, ValidPubKey()));
        Assert.ThrowsExactly<ArgumentNullException>(() =>
            new HsmCliTransactionSigner("echo", null, null!));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new HsmCliTransactionSigner("echo", null, Array.Empty<byte>()));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new HsmCliTransactionSigner("echo", null, ValidPubKey(), commandTimeout: TimeSpan.Zero));
    }

    [TestMethod]
    public void Account_Scope_And_PlaceholderWitness_MatchNeoSecp256r1()
    {
        var pub = ValidPubKey();
        using var signer = new HsmCliTransactionSigner("echo", ["arg1"], pub, WitnessScope.Global);
        var point = ECPoint.DecodePoint(pub, ECCurve.Secp256r1);
        var expectedRedeem = Contract.CreateSignatureRedeemScript(point);
        var expectedAccount = expectedRedeem.ToScriptHash();

        Assert.AreEqual(expectedAccount, signer.Account);
        Assert.AreEqual(WitnessScope.Global, signer.Scope);

        var placeholder = signer.CreatePlaceholderWitness();
        CollectionAssert.AreEqual(expectedRedeem, placeholder.VerificationScript.ToArray());
        Assert.AreEqual(0, placeholder.InvocationScript.Length);
    }

    [TestMethod]
    public void SigningRequest_PreservesFullUintNetworkAndBase64SignData()
    {
        var signData = Enumerable.Repeat((byte)42, 36).ToArray();
        const uint network = 0x9000_0001u; // > int.MaxValue
        var json = HsmCliTransactionSigner.BuildSigningRequest(signData, network);
        var doc = System.Text.Json.JsonSerializer.Deserialize<HsmCliTransactionSigner.SigningRequest>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.IsNotNull(doc);
        Assert.AreEqual(Convert.ToBase64String(signData), doc.SignData);
        Assert.AreEqual(network, doc.Network);
    }

    [TestMethod]
    public void ParseSigningResponse_RoundTripsSuccessAndFailure()
    {
        var sig = Convert.ToBase64String(new byte[64]);
        var ok = HsmCliTransactionSigner.ParseSigningResponse($"{{\"success\":true,\"signature\":\"{sig}\"}}");
        Assert.IsTrue(ok.Success);
        Assert.AreEqual(sig, ok.Signature);

        var err = HsmCliTransactionSigner.ParseSigningResponse("{\"success\":false,\"error\":\"hsm offline\"}");
        Assert.IsFalse(err.Success);
        Assert.AreEqual("hsm offline", err.Error);
    }

    [TestMethod]
    public void Dispose_IsIdempotent_AndBlocksSubsequentCalls()
    {
        var signer = new HsmCliTransactionSigner("echo", null, ValidPubKey());
        signer.Dispose();
        signer.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => signer.CreatePlaceholderWitness());
    }
}
