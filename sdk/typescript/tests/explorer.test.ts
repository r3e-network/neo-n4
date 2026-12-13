import { createHash } from "node:crypto";
import { readFileSync } from "node:fs";
import { describe, expect, it, vi } from "vitest";
import { L2RpcClient, L2RpcProtocolError } from "../src/index.js";
import {
  audit, chainId, depositCommand, depositStatus, faucetPlan, unsigned, verifyProof, withdrawal,
} from "../../web-explorer/explorer.js";

const cases = JSON.parse(readFileSync(new URL("../../conformance/vectors/v1.json", import.meta.url), "utf8")).rpc.cases;
const sample = cases.find((c: { name: string }) => c.name === "batch-nonuniform-root").result;
const root = sample.withdrawalRoot as string;
const first = createHash("sha256").update(Buffer.from(sample.encoded, "hex")).digest();
const commitmentHash = "0x" + createHash("sha256").update(first).digest().reverse().toString("hex");
// MerkleProofSerializer.Encode(tree.GetProof(2)) for the three-leaf SharedBridge withdrawal fixture.
const leaf = "0x9fc9e7f74ac16dda51725a19d5aa4d830a3ddfb1e565f860da5062c834399aa2";
const proof = "A29A3934C86250DA60F865E5B1DF3D0A834DAAD5195A7251DA6DC14AF7E7C99F02000000020000000000000002000000" +
  "A29A3934C86250DA60F865E5B1DF3D0A834DAAD5195A7251DA6DC14AF7E7C99F6EE9DC5D85B9961945D6E5F7C77EB76B749C084BFA7BB6B04FC38503857ADC98";

function client(handler: (method: string, params: unknown[]) => unknown) {
  return new L2RpcClient({
    endpoint: "http://localhost:30332", chainId: 1099,
    fetch: async (_, init) => {
      const { id, method, params } = JSON.parse(String(init?.body));
      return Response.json({ jsonrpc: "2.0", id, result: handler(method, params) });
    },
  });
}

describe("Web Explorer inputs and plans", () => {
  it("preserves uint64 values without decimal rounding or exponent coercion", () => {
    expect(unsigned("18446744073709551615", "batch")).toBe((1n << 64n) - 1n);
    for (const text of ["", "01", "1e2", "-1", "1.9", "18446744073709551616"]) {
      expect(() => unsigned(text, "batch")).toThrow();
      expect(() => chainId(text)).toThrow();
    }
    expect(() => chainId("0")).toThrow();
    expect(chainId("0", true)).toBe(0);
    expect(() => chainId("4294967296")).toThrow();
  });

  it("builds commands only from typed fields and separates faucet reminders", () => {
    const address = "a".repeat(40);
    const command = depositCommand(1099, address, address, address, "9007199254740993");
    expect(command).toContain("--target-chain 1099 --recipient 0x" + address + " --amount 9007199254740993");
    for (const bad of ["0".repeat(40), address + " --extra", "a"]) {
      expect(() => depositCommand(1099, bad, address, address, "1")).toThrow();
      expect(() => faucetPlan(1099, address, address, bad)).toThrow();
    }
    expect(() => depositCommand(1099, address, address, address, "0")).toThrow();
    const plan = faucetPlan(1099, address, address, address);
    expect(plan.key).toBe(faucetPlan(1099, address, address, address.toUpperCase()).key);
    expect(plan.key).not.toBe(faucetPlan(1100, address, address, address).key);
    expect(plan.key).not.toBe(faucetPlan(1099, address, "b".repeat(40), address).key);
    for (const line of [plan.status, plan.drip]) {
      expect(line).toContain("--target-chain 1099");
      expect(line).toContain("--asset 0x" + address);
      expect(line).toContain("--journal ./faucet-journal");
    }
  });

  it("binds unscoped deposits to the destination before looking up the source and nonce", async () => {
    const handler = vi.fn(() => ({ chainId: 1100, level: 2 }));
    await expect(depositStatus(client(handler), "0", "42")).rejects.toThrow(/chainId/);
    expect(handler).toHaveBeenCalledExactlyOnceWith("getsecuritylevel", [1099]);
    const tracked = client((method, params) => method === "getsecuritylevel" ? { chainId: 1099, level: 2 } :
      { sourceChainId: params[0], nonce: params[1], consumedOnL2: false, includedInBatch: null });
    expect(await depositStatus(tracked, "0", "42")).toContain("Pending");
  });
});

describe("state-root continuity", () => {
  it("rejects incomplete and out-of-range requests without reporting success", async () => {
    const handler = vi.fn(() => null);
    const rpc = client(handler);
    for (const [from, count] of [["1", "0"], ["1", "1"], ["1", "1001"], ["1.5", "2"], ["18446744073709551615", "2"]])
      await expect(audit(rpc, from, count, vi.fn())).rejects.toThrow();
    expect(handler).not.toHaveBeenCalled();
    await expect(audit(rpc, "1", "3", vi.fn())).rejects.toThrow("Audit incomplete");
    expect(handler).toHaveBeenCalledOnce();
  });

  it("requires every adjacency, including the last, and handles uint64 max", async () => {
    const rpc = client(() => null);
    const first = { ...sample, postStateRoot: root.toUpperCase() };
    const next = { ...sample, preStateRoot: root };
    const get = vi.spyOn(rpc, "getBatch").mockResolvedValueOnce(first).mockResolvedValueOnce(next);
    const max = (1n << 64n) - 1n;
    expect(await audit(rpc, String(max - 1n), "2", vi.fn())).toContain("1 consecutive");
    expect(get).toHaveBeenLastCalledWith(max);
    get.mockResolvedValueOnce(first).mockResolvedValueOnce(next).mockResolvedValueOnce(null);
    await expect(audit(rpc, "7", "3", vi.fn())).rejects.toThrow("Batch #9 is unavailable");
    get.mockResolvedValueOnce(first).mockResolvedValueOnce(next).mockResolvedValueOnce(first);
    await expect(audit(rpc, "7", "3", vi.fn())).rejects.toThrow("Continuity broken at batch #9");
  });
});

describe("withdrawal verification", () => {
  it("verifies a nonzero byte offset and rejects invalid leaves, paths, siblings and trailing bytes", async () => {
    const bytes = Uint8Array.from(Buffer.from("AB" + proof + "CD", "hex")).subarray(1, 113);
    expect(await verifyProof(bytes, leaf, root)).toEqual({ index: 2, depth: 2 });
    for (const i of [0, 32, 35, 36, 43, 44, 48, 111]) {
      const changed = bytes.slice();
      changed[i] ^= 1;
      await expect(verifyProof(changed, leaf, root)).rejects.toThrow();
    }
    for (const bad of [bytes.slice(0, 47), bytes.slice(0, 111), new Uint8Array(113)])
      await expect(verifyProof(bad, leaf, root)).rejects.toThrow();
  });

  it.each([
    [{ status: 3 }, "missing commitmentHash"],
    [{ status: 3, commitmentHash: leaf }, "commitmentHash mismatch"],
    [{ status: 4, commitmentHash: null }, "Reverted"],
    [{ status: 0, commitmentHash: null }, "Unknown"],
  ] as const)("withholds stale withdrawal proof results for %j", async (status, message) => {
    const rpc = client((method, params) => {
      if (method === "getl2batch") return sample;
      if (method === "getl2withdrawalproof") return proof;
      expect(params).toEqual([1099, "7", true]);
      return { chainId: 1099, batchNumber: "7", ...status };
    });
    await expect(withdrawal(rpc, "7", leaf, root)).rejects.toThrow(message);
  });

  it("honors cancellation before requesting commitment status", async () => {
    const handler = vi.fn(() => sample);
    const rpc = client(handler);
    const batch = await rpc.getBatch(7n);
    const signal = AbortSignal.abort();
    await expect(rpc.waitForCommitmentFinality(batch!, { signal })).rejects.toThrow("aborted by caller");
    await expect(rpc.getCommitmentStatus(batch!, { signal })).rejects.toThrow("aborted by caller");
    expect(handler).toHaveBeenCalledOnce();
  });

  it("treats pending inclusion separately from finality and checks a pinned root first", async () => {
    const handler = vi.fn((method: string) => ({
      getl2batch: sample,
      getl2batchstatus: { chainId: 1099, batchNumber: "7", status: 1, commitmentHash },
      getl2withdrawalproof: proof,
    })[method]);
    const rpc = client(handler);
    await expect(withdrawal(rpc, "7", leaf, leaf)).rejects.toThrow("differs");
    expect(handler).toHaveBeenCalledOnce();
    expect(await withdrawal(rpc, "7", leaf, root)).toContain("Finality is unconfirmed");
  });

  it("checks every structured commitment field before using the roots", async () => {
    for (const field of [
      "preStateRoot", "postStateRoot", "txRoot", "receiptRoot", "withdrawalRoot",
      "l2ToL1MessageRoot", "l2ToL2MessageRoot", "daCommitment", "publicInputHash",
    ]) {
      await expect(client(() => ({ ...sample, [field]: leaf })).getBatch(7n)).rejects.toThrow(L2RpcProtocolError);
    }
    for (const change of [{ proofType: 2 }, { lastBlock: "1" }, { encoded: sample.encoded + "00" },
      { encoded: sample.encoded.slice(0, 634) + "04000000" + sample.proof }]) {
      await expect(client(() => ({ ...sample, ...change })).getBatch(7n)).rejects.toThrow(L2RpcProtocolError);
    }
    const upper = { ...sample, withdrawalRoot: root.toUpperCase(), encoded: "0x" + sample.encoded.toLowerCase() };
    expect((await client(() => upper).getBatch(7n))?.proof).toBe(sample.proof);
  });
});
