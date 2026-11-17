using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.L2.Batch;

namespace Neo.L2.IntegrationTests;

/// <summary>
/// CI gate: the current C# public-inputs domain is the 384-byte V2 layout
/// (348 historical bytes ‖ forcedInclusionCount u32 LE ‖ forcedQueueBinding 32 bytes).
/// </summary>
/// <remarks>
/// Paired with <c>bridge/neo-execution-core/tests/canonical_encoding_parity.rs</c>, which asserts
/// the shared V2 fixture hashes equal <c>hash_public_inputs_v2</c>. The legacy 352-byte V1 domain
/// remains available only for explicitly versioned historical artifacts.
/// </remarks>
[TestClass]
public class UT_PublicInputsWireDigestGate
{
    [TestMethod]
    public void PublicInputsSize_Is384ByteV2Domain()
    {
        Assert.AreEqual(384, BatchSerializer.PublicInputsSize);
        Assert.AreEqual(352, BatchSerializer.LegacyPublicInputsSize);
    }
}
