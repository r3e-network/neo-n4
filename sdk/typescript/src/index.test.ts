import { describe, it, expect } from "vitest";
import {
  BatchStatus,
  L2RpcClient,
  L2RpcServerError,
  L2RpcTransportError,
  L2RpcProtocolError,
  L2RpcMismatchedChainIdError,
  SecurityLevel,
  DAMode,
  SequencerModel,
  ExitModel,
} from "./index.js";

/**
 * Stub fetch: captures requests + returns canned JSON-RPC responses.
 * Mirrors the .NET StubHttpHandler tests in tests/Neo.L2.Sdk.UnitTests.
 */
function stubFetch(handler: (method: string, params: unknown[]) => unknown): typeof fetch {
  return async (input: RequestInfo | URL, init?: RequestInit) => {
    const body = JSON.parse(init!.body as string) as { method: string; params: unknown[]; id: number };
    const result = handler(body.method, body.params);
    return {
      ok: true,
      status: 200,
      json: async () => ({ jsonrpc: "2.0", id: body.id, result }),
      text: async () => "",
    } as unknown as Response;
  };
}

function rejectingFetch(status: number, body: string): typeof fetch {
  return async () => {
    return {
      ok: false,
      status,
      statusText: "Bad Gateway",
      text: async () => body,
      json: async () => ({}),
    } as unknown as Response;
  };
}

describe("L2RpcClient", () => {
  const ENDPOINT = "http://node.example:30332";
  const CHAIN_ID = 1099;

  describe("construction", () => {
    it("rejects non-http endpoint", () => {
      expect(() => new L2RpcClient({ endpoint: "ftp://example.com", chainId: 1 })).toThrow();
    });

    it("rejects invalid URL", () => {
      expect(() => new L2RpcClient({ endpoint: "not-a-url", chainId: 1 })).toThrow();
    });

    it("rejects chainId 0 (reserved for L1)", () => {
      expect(() => new L2RpcClient({ endpoint: ENDPOINT, chainId: 0 })).toThrow();
    });
  });

  describe("getLatestStateRoot", () => {
    it("returns the string result", async () => {
      const expected = "0x" + "a".repeat(64);
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch((method, params) => {
          expect(method).toBe("getl2stateroot");
          expect(params).toEqual([CHAIN_ID]);
          return expected;
        }),
      });
      expect(await client.getLatestStateRoot()).toBe(expected);
    });
  });

  describe("getStateRootAt", () => {
    it("includes the batch number in params as a string (u64 precision-safe)", async () => {
      const expected = "0x" + "b".repeat(64);
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch((method, params) => {
          expect(method).toBe("getl2stateroot");
          // Wire-format: the SDK serializes the u64 batch number as a JSON string so
          // that values above 2^53 are not silently truncated by JS Number. Server's
          // L2RpcMethods.ReadULong accepts JString via ulong.Parse.
          expect(params).toEqual([CHAIN_ID, "42"]);
          return expected;
        }),
      });
      expect(await client.getStateRootAt(42n)).toBe(expected);
    });

    it("preserves precision for batch numbers above 2^53", async () => {
      const expected = "0x" + "c".repeat(64);
      const big = (1n << 60n) + 17n; // > 2^53; Number(big) would silently truncate
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch((method, params) => {
          expect(method).toBe("getl2stateroot");
          expect(params).toEqual([CHAIN_ID, big.toString()]);
          return expected;
        }),
      });
      expect(await client.getStateRootAt(big)).toBe(expected);
    });
  });

  describe("getWithdrawalProof", () => {
    it("decodes hex bytes", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch(() => "CAFEBABE"),
      });
      const got = await client.getWithdrawalProof("0x" + "1".repeat(64));
      expect(got).toEqual(new Uint8Array([0xca, 0xfe, 0xba, 0xbe]));
    });

    it("returns null for unknown leaf", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch(() => null),
      });
      expect(await client.getWithdrawalProof("0x" + "1".repeat(64))).toBeNull();
    });
  });

  describe("getDepositStatus", () => {
    it("decodes nullable includedInBatch", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch(() => ({
          sourceChainId: 1,
          nonce: "42",
          consumedOnL2: false,
          includedInBatch: null,
        })),
      });
      const got = await client.getDepositStatus(1, 42n);
      expect(got).toEqual({
        sourceChainId: 1,
        nonce: 42n,
        consumedOnL2: false,
        includedInBatch: null,
      });
    });

    it("returns null when server reports untracked", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch(() => null),
      });
      expect(await client.getDepositStatus(1, 42n)).toBeNull();
    });
  });

  describe("getSecurityLabel", () => {
    it("decodes all five §16.2 dimensions", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch(() => ({
          chainId: CHAIN_ID,
          securityLevel: SecurityLevel.Validium,
          daMode: DAMode.NeoFS,
          gatewayEnabled: true,
          sequencer: SequencerModel.DbftCommittee,
          exit: ExitModel.Delayed,
        })),
      });
      const got = await client.getSecurityLabel();
      expect(got.securityLevel).toBe(SecurityLevel.Validium);
      expect(got.daMode).toBe(DAMode.NeoFS);
      expect(got.gatewayEnabled).toBe(true);
      expect(got.sequencer).toBe(SequencerModel.DbftCommittee);
      expect(got.exit).toBe(ExitModel.Delayed);
    });
  });

  describe("error taxonomy", () => {
    it("server-side JSON-RPC error → L2RpcServerError with code", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: async (_input: RequestInfo | URL, init?: RequestInit) => {
          const body = JSON.parse(init!.body as string) as { id: number };
          return {
            ok: true,
            status: 200,
            json: async () => ({ jsonrpc: "2.0", id: body.id, error: { code: -32000, message: "node not synced" } }),
            text: async () => "",
          } as unknown as Response;
        },
      });
      try {
        await client.getLatestStateRoot();
        expect.fail("should have thrown");
      } catch (e) {
        expect(e).toBeInstanceOf(L2RpcServerError);
        expect((e as L2RpcServerError).code).toBe(-32000);
      }
    });

    it("HTTP non-2xx → L2RpcTransportError", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: rejectingFetch(502, "upstream unavailable"),
      });
      await expect(client.getLatestStateRoot()).rejects.toThrow(L2RpcTransportError);
    });

    it("malformed JSON → L2RpcProtocolError", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: async () => ({
          ok: true,
          status: 200,
          json: async () => { throw new Error("unexpected token"); },
          text: async () => "{not json",
        } as unknown as Response),
      });
      await expect(client.getLatestStateRoot()).rejects.toThrow(L2RpcProtocolError);
    });

    it("mismatched chainId → L2RpcMismatchedChainIdError", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: stubFetch(() => ({
          chainId: 9999,  // wrong!
          level: SecurityLevel.Optimistic,
        })),
      });
      await expect(client.getSecurityLevel()).rejects.toThrow(L2RpcMismatchedChainIdError);
    });

    it("response id mismatch → L2RpcProtocolError", async () => {
      const client = new L2RpcClient({
        endpoint: ENDPOINT,
        chainId: CHAIN_ID,
        fetch: async () => ({
          ok: true,
          status: 200,
          json: async () => ({ jsonrpc: "2.0", id: 99999, result: "0x" + "a".repeat(64) }),
          text: async () => "",
        } as unknown as Response),
      });
      await expect(client.getLatestStateRoot()).rejects.toThrow(L2RpcProtocolError);
    });
  });
});

/**
 * Regression tests for the audit findings that made the SDK return WRONG DATA rather
 * than fail loudly.
 */
describe("L2RpcClient — numeric precision and enum safety", () => {
  const ENDPOINT = "http://node.example:30332";
  const CHAIN_ID = 1099;

  function stubFetch(handler: (method: string, params: unknown[]) => unknown): typeof fetch {
    return async (input: RequestInfo | URL, init?: RequestInit) => {
      const body = JSON.parse(init!.body as string) as { method: string; params: unknown[]; id: number };
      const result = handler(body.method, body.params);
      return {
        ok: true,
        status: 200,
        json: async () => ({ jsonrpc: "2.0", id: body.id, result }),
        text: async () => "",
      } as unknown as Response;
    };
  }

  it("rejects a JS number u64 argument instead of silently truncating it", async () => {
    // 2^53 + 1 cannot be represented exactly as a JS number. Passing it as a `number`
    // used to reach the wire as 9007199254740992 — a DIFFERENT batch number — and
    // `getStateRootAt` has no response cross-check, so the caller silently received the
    // state root of the wrong batch.
    let sentParams: unknown[] = [];
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: stubFetch((_method, params) => {
        sentParams = params;
        return "0x" + "a".repeat(64);
      }),
    });

    await expect(
      client.getStateRootAt(9007199254740993 as unknown as bigint),
    ).rejects.toThrow(L2RpcProtocolError);
    // The request must never have been sent with the truncated value.
    expect(sentParams).toHaveLength(0);
  });

  it("rejects a JS number for every u64 parameter", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: stubFetch(() => ({})),
    });
    await expect(client.getBatch(42 as unknown as bigint)).rejects.toThrow(L2RpcProtocolError);
    await expect(client.getBatchStatus(42 as unknown as bigint)).rejects.toThrow(L2RpcProtocolError);
    await expect(client.getDepositStatus(1, 42 as unknown as bigint)).rejects.toThrow(
      L2RpcProtocolError,
    );
  });

  it("accepts a bigint u64 argument", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: stubFetch((_method, params) => ({
        chainId: CHAIN_ID,
        batchNumber: params[1],
        status: 3,
        statusName: "Finalized",
      })),
    });
    const status = await client.getBatchStatus(42n);
    expect(status.batchNumber).toBe(42n);
  });

  it("rejects an out-of-range enum byte", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: stubFetch(() => ({
        chainId: CHAIN_ID,
        securityLevel: 200,
        daMode: 201,
        gatewayEnabled: true,
        sequencer: 202,
        exit: 203,
      })),
    });
    await expect(client.getSecurityLabel()).rejects.toThrow(L2RpcProtocolError);
  });

  it("rejects an out-of-range batch status byte", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: stubFetch(() => ({ chainId: CHAIN_ID, status: 99, statusName: "bogus" })),
    });
    await expect(client.getBatchStatus(1n)).rejects.toThrow(L2RpcProtocolError);
  });

  it("exposes the server error `data` field", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: async (_input, init) => {
        const body = JSON.parse(init!.body as string) as { id: number };
        return {
          ok: true,
          status: 200,
          json: async () => ({
            jsonrpc: "2.0",
            id: body.id,
            error: { code: -32602, message: "Invalid params", data: "chainId 9999 differs from local 1001" },
          }),
          text: async () => "",
        } as unknown as Response;
      },
    });
    await expect(client.getLatestStateRoot()).rejects.toMatchObject({
      code: -32602,
      data: "chainId 9999 differs from local 1001",
    });
  });

  it("preserves a non-object server error payload", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: async (_input, init) => {
        const body = JSON.parse(init!.body as string) as { id: number };
        return {
          ok: true,
          status: 200,
          json: async () => ({ jsonrpc: "2.0", id: body.id, error: "upstream exploded" }),
          text: async () => "",
        } as unknown as Response;
      },
    });
    await expect(client.getLatestStateRoot()).rejects.toThrow(/upstream exploded/);
  });

  it("times out while the response BODY is still pending", async () => {
    // The timeout must cover the body read, not just the response headers. A server that
    // sends headers and then stalls used to hang the caller forever.
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      timeoutMs: 120,
      fetch: (_input, init) =>
        new Promise((_resolve, reject) => {
          const signal = init!.signal as AbortSignal;
          signal.addEventListener("abort", () => {
            const error = new Error("aborted");
            error.name = "AbortError";
            reject(error);
          });
        }),
    });
    await expect(client.getLatestStateRoot()).rejects.toThrow(L2RpcTransportError);
  });

  it("decodes optional executionProfile and rejects oversized responses", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: stubFetch(() => ({
        chainId: CHAIN_ID,
        securityLevel: SecurityLevel.Validity,
        daMode: DAMode.Local,
        gatewayEnabled: true,
        sequencer: SequencerModel.Decentralized,
        exit: ExitModel.Permissionless,
        executionProfile: "neovm2-riscv",
      })),
    });
    const label = await client.getSecurityLabel();
    expect(label.executionProfile).toBe("neovm2-riscv");
    expect(label.daMode).toBe(DAMode.Local);
    expect(label.sequencer).toBe(SequencerModel.Decentralized);

    const oversizedClient = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: async () =>
        new Response("{}", {
          status: 200,
          headers: { "content-length": String(17 * 1024 * 1024) },
        }),
    });
    await expect(oversizedClient.getLatestStateRoot()).rejects.toThrow(L2RpcProtocolError);
  });

  it("rejects URL userinfo and invalid timeoutMs at construction", () => {
    expect(() => new L2RpcClient({ endpoint: "https://user:pass@node.example:30332", chainId: CHAIN_ID })).toThrow();
    expect(() => new L2RpcClient({ endpoint: ENDPOINT, chainId: CHAIN_ID, timeoutMs: 0 })).toThrow();
    expect(() => new L2RpcClient({ endpoint: ENDPOINT, chainId: CHAIN_ID, timeoutMs: Number.NaN })).toThrow();
  });

  it("bounds streamed non-2xx error bodies instead of reading unbounded text", async () => {
    const hugeChunk = new Uint8Array(64 * 1024).fill(65);
    let cancelled = false;
    const stream = new ReadableStream<Uint8Array>({
      pull(controller) {
        controller.enqueue(hugeChunk);
      },
      cancel() {
        cancelled = true;
      },
    });
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      fetch: async () => new Response(stream, { status: 502 }),
    });
    await expect(client.getLatestStateRoot()).rejects.toThrow(L2RpcTransportError);
    expect(cancelled).toBe(true);
  });

  it("requires an explicit nullable latestBatchNumber field", async () => {
    const client = new L2RpcClient({
      endpoint: ENDPOINT, chainId: CHAIN_ID,
      fetch: stubFetch(() => ({ chainId: CHAIN_ID })),
    });
    await expect(client.getLatestBatchNumber()).rejects.toThrow(L2RpcProtocolError);
  });

  it("cancels an in-flight status request at the finality deadline", async () => {
    let aborted = false;
    const client = new L2RpcClient({
      endpoint: ENDPOINT, chainId: CHAIN_ID, timeoutMs: 1000,
      fetch: (_, init) => new Promise<Response>((_, reject) => {
        init!.signal!.addEventListener("abort", () => {
          aborted = true;
          reject(new DOMException("cancelled", "AbortError"));
        });
      }),
    });
    await expect(client.waitForBatchFinality(7n, { timeoutMs: 50 })).rejects.toThrow(/did not reach Finalized/);
    expect(aborted).toBe(true);
  });

  it("does not poll again at the finality deadline", async () => {
    let polls = 0;
    const client = new L2RpcClient({
      endpoint: ENDPOINT, chainId: CHAIN_ID,
      fetch: stubFetch(() => ({
        chainId: CHAIN_ID, batchNumber: "7",
        status: ++polls === 1 ? BatchStatus.Pending : BatchStatus.Finalized,
      })),
    });
    await expect(client.waitForBatchFinality(7n, { timeoutMs: 50, pollIntervalMs: 500 }))
      .rejects.toThrow(/did not reach Finalized/);
    expect(polls).toBe(1);
  });

  it("supports custom headers, getLatestBatchNumber, and waitForBatchFinality", async () => {
    const seenHeaders: string[] = [];
    let pollCount = 0;
    const client = new L2RpcClient({
      endpoint: ENDPOINT,
      chainId: CHAIN_ID,
      headers: { Authorization: "Bearer tok" },
      fetch: async (_input, init) => {
        const hdrs = (init?.headers ?? {}) as Record<string, string>;
        seenHeaders.push(hdrs.Authorization ?? "");
        const req = JSON.parse(String(init?.body ?? "{}")) as { id: number; method: string; params: unknown[] };
        if (req.method === "getlatestbatchnumber") {
          const latest = pollCount === 0 ? null : "42";
          pollCount += 1;
          return new Response(
            JSON.stringify({ jsonrpc: "2.0", id: req.id, result: { chainId: CHAIN_ID, latestBatchNumber: latest } }),
          );
        }
        if (req.method === "getl2batchstatus") {
          pollCount += 1;
          const finalized = pollCount >= 4;
          return new Response(
            JSON.stringify({
              jsonrpc: "2.0",
              id: req.id,
              result: {
                chainId: CHAIN_ID,
                batchNumber: "42",
                status: finalized ? BatchStatus.Finalized : BatchStatus.Pending,
                statusName: finalized ? "Finalized" : "Pending",
              },
            }),
          );
        }
        throw new Error(`unexpected method ${req.method}`);
      },
    });

    expect(await client.getLatestBatchNumber()).toBeNull();
    expect(await client.getLatestBatchNumber()).toBe(42n);
    const status = await client.waitForBatchFinality(42n, { timeoutMs: 2000, pollIntervalMs: 5 });
    expect(status.status).toBe(BatchStatus.Finalized);
    expect(seenHeaders.every((h) => h === "Bearer tok")).toBe(true);

    const aborted = new AbortController();
    aborted.abort();
    await expect(client.getLatestBatchNumber({ signal: aborted.signal })).rejects.toThrow(L2RpcTransportError);
  });
});
