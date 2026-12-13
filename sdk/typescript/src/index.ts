/**
 * @neo-n4/sdk — typed TypeScript client for the Neo Elastic Network L2 RPC surface.
 * Wire-compatible with any node running Neo.Plugins.L2Rpc (doc.md §14.1 plus getlatestbatchnumber).
 *
 * Mirrors the .NET reference SDK in src/Neo.L2.Sdk: same method names, same
 * 4-way exception split, same chainId cross-check.
 */

/* ─────────────────────── enum mirrors of doc.md §16.2 ─────────────────────── */

export enum SecurityLevel {
  Sidechain = 0,
  Settled = 1,
  Optimistic = 2,
  Validity = 3,
  Validium = 4,
}

export enum DAMode {
  L1 = 0,
  NeoFS = 1,
  External = 2,
  DAC = 3,
  /**
   * Local filesystem DA — a development-only mode.
   *
   * The C# `DAMode.Local` value is `byte.MaxValue` (255), which is OUTSIDE the range of the
   * four production modes above. It must be represented here explicitly, otherwise a node
   * running in local-DA mode would return 255 and the SDK would hand the caller a bare
   * number that no enum member describes.
   */
  Local = 255,
}

export enum SequencerModel {
  Centralized = 0,
  DbftCommittee = 1,
  /**
   * Permissionless decentralized sequencer set — anyone may propose ordering.
   *
   * Named to match the authoritative C# `SequencerModel.Decentralized`. The previous
   * "PoSRotation" name described a DIFFERENT model (proof-of-stake rotation), so the SDK
   * was advertising a sequencer model the chain does not actually run.
   */
  Decentralized = 2,
}

export enum ExitModel {
  Permissionless = 0,
  Delayed = 1,
  OperatorAssisted = 2,
}

export enum ProofType {
  None = 0,
  Multisig = 1,
  Optimistic = 2,
  Zk = 3,
}

export enum BatchStatus {
  Unknown = 0,
  Pending = 1,
  Challengeable = 2,
  Finalized = 3,
  Reverted = 4,
}

/* ─────────────────────────── typed RPC responses ──────────────────────────── */

export interface L2BatchView {
  chainId: number;
  batchNumber: bigint;
  firstBlock: bigint;
  lastBlock: bigint;
  preStateRoot: string;
  postStateRoot: string;
  txRoot: string;
  receiptRoot: string;
  withdrawalRoot: string;
  l2ToL1MessageRoot: string;
  l2ToL2MessageRoot: string;
  daCommitment: string;
  publicInputHash: string;
  proofType: ProofType;
  /** Raw proof bytes as hex string. */
  proof: string;
  /** Canonical wire-format batch encoding as hex string. */
  encoded: string;
}

export interface BatchStatusResponse {
  chainId: number;
  batchNumber: bigint;
  status: BatchStatus;
  statusName: string;
}

export interface DepositStatusResponse {
  sourceChainId: number;
  nonce: bigint;
  consumedOnL2: boolean;
  /** Null when still pending; otherwise the batch number that consumed the deposit. */
  includedInBatch: bigint | null;
}

export interface SecurityLevelResponse {
  chainId: number;
  level: SecurityLevel;
}

export interface SecurityLabelResponse {
  chainId: number;
  securityLevel: SecurityLevel;
  daMode: DAMode;
  gatewayEnabled: boolean;
  sequencer: SequencerModel;
  exit: ExitModel;
  executionProfile?: string;
}

/* ─────────────────────────── error taxonomy ────────────────────────────── */

export abstract class L2RpcError extends Error {
  constructor(public readonly method: string, message: string) {
    super(`${method}: ${message}`);
    this.name = new.target.name;
  }
}

/** HTTP-layer failure (timeout, connection refused, non-2xx). Retry-safe. */
export class L2RpcTransportError extends L2RpcError {}

/** JSON-RPC envelope or parse failure (bad shape, mismatched id). NOT retry-safe. */
export class L2RpcProtocolError extends L2RpcError {}

/** Server returned a JSON-RPC error response. Carries the int code. */
export class L2RpcServerError extends L2RpcError {
  /**
   * @param data The server's `data` field, when present.
   *
   * Neo's `RpcError.ToJson()` carries the actionable detail (e.g. the parameter-validation
   * message) in `data`. Exposing it lets callers branch on the real cause instead of
   * parsing the combined message string.
   */
  constructor(
    method: string,
    public readonly code: number,
    message: string,
    public readonly data?: string,
  ) {
    super(method, `server error ${code}: ${message}`);
  }
}

/** Server's chainId differs from the client's. Config error — don't retry. */
export class L2RpcMismatchedChainIdError extends L2RpcError {
  /** `subject` names a caller-supplied value such as a batch. Omit it when the server returned the chainId. */
  constructor(
    method: string,
    public readonly expected: number,
    public readonly got: number,
    subject?: string,
  ) {
    super(
      method,
      subject === undefined
        ? `server returned chainId ${got}, expected ${expected}`
        : `${subject} has chainId ${got}, expected ${expected}`,
    );
  }
}

/* ─────────────────────────── client ────────────────────────────── */

export interface L2RpcClientOptions {
  /** RPC endpoint URL (http:// or https://). */
  endpoint: string;
  /** Expected chain id; cross-checked on every response field that includes one. */
  chainId: number;
  /** Optional fetch impl (default: globalThis.fetch). Lets tests inject a stub. */
  fetch?: typeof fetch;
  /** Optional request timeout in ms (default 30000). */
  timeoutMs?: number;
  /** Optional extra HTTP headers applied to every JSON-RPC POST request (e.g. Authorization). */
  headers?: Record<string, string>;
}

/**
 * Production client for an L2 node's RPC endpoint. Thread-safe: each call gets
 * its own monotonic JSON-RPC id. Constructor validates the endpoint URL +
 * rejects non-http(s) schemes so misconfiguration surfaces early.
 */
export class L2RpcClient {
  private readonly endpoint: URL;
  public readonly chainId: number;
  private readonly fetchImpl: typeof fetch;
  private readonly timeoutMs: number;
  private readonly defaultHeaders: Record<string, string>;
  private nextId = 0;

  constructor(opts: L2RpcClientOptions) {
    if (!opts.endpoint) throw new Error("endpoint required");
    let url: URL;
    try {
      url = new URL(opts.endpoint);
    } catch (e) {
      throw new Error(`invalid endpoint URL: ${(e as Error).message}`);
    }
    if (url.protocol !== "http:" && url.protocol !== "https:") {
      throw new Error(`endpoint scheme '${url.protocol}' must be http(s):`);
    }
    if (!url.hostname) {
      throw new Error("endpoint URL must contain a hostname");
    }
    if (url.username || url.password) {
      throw new Error("endpoint URL must not contain userinfo credentials");
    }
    const timeoutMs = opts.timeoutMs ?? 30_000;
    if (typeof timeoutMs !== "number" || !Number.isFinite(timeoutMs) || timeoutMs <= 0) {
      throw new Error(`timeoutMs must be a positive finite number; got ${String(opts.timeoutMs)}`);
    }
    requireU32(opts.chainId, "chainId", false);
    this.endpoint = url;
    this.chainId = opts.chainId;
    this.fetchImpl = opts.fetch ?? globalThis.fetch.bind(globalThis);
    this.timeoutMs = timeoutMs;
    this.defaultHeaders = opts.headers ? { ...opts.headers } : {};
  }

  /** getl2batch — full batch commitment for batchNumber; null if not yet sealed. */
  async getBatch(batchNumber: bigint): Promise<L2BatchView | null> {
    // Send as JSON string to preserve full u64 precision — `Number(bigint)` silently
    // truncates above 2^53-1. Server's L2RpcMethods.ReadULong accepts JString via
    // ulong.Parse, matching the Rust + .NET SDKs which pass full 64-bit unsigned.
    const result = await this.call("getl2batch", [this.chainId, u64Wire(batchNumber, "batchNumber")]);
    if (result === null) return null;
    if (typeof result !== "object" || result === null)
      throw new L2RpcProtocolError("getl2batch", "expected object response");
    this.assertChainId(result as object, "getl2batch");
    const batch = parseBatchView(result as Record<string, unknown>, "getl2batch");
    if (batch.batchNumber.toString() !== batchNumber.toString())
      throw new L2RpcProtocolError(
        "getl2batch",
        `response batchNumber ${batch.batchNumber} does not match request ${batchNumber}`,
      );
    validateCommitment(batch);
    return batch;
  }

  /** getl2batchstatus — pending / finalized / challenged / etc. */
  async getBatchStatus(batchNumber: bigint, options?: { signal?: AbortSignal }): Promise<BatchStatusResponse> {
    return this.readBatchStatus(batchNumber, options?.signal);
  }

  private async readBatchStatus(
    batchNumber: bigint, signal?: AbortSignal, expectedHash?: string,
  ): Promise<BatchStatusResponse> {
    const params: unknown[] = [this.chainId, u64Wire(batchNumber, "batchNumber")];
    if (expectedHash !== undefined) params.push(true);
    const result = await this.call("getl2batchstatus", params, signal);
    if (typeof result !== "object" || result === null)
      throw new L2RpcProtocolError("getl2batchstatus", "expected object response");
    this.assertChainId(result, "getl2batchstatus");
    const r = result as Record<string, unknown>;
    const status = requireEnumValue(r.status, "getl2batchstatus", "status", ALLOWED_BATCH_STATUSES) as BatchStatus;
    const statusName = BatchStatus[status];
    if (r.statusName !== undefined && r.statusName !== statusName)
      throw new L2RpcProtocolError("getl2batchstatus", `statusName does not match status ${status} (${statusName})`);
    const response: BatchStatusResponse = {
      chainId: requireU32Value(r.chainId, "getl2batchstatus", "chainId"),
      batchNumber: parseU64Wire(r.batchNumber, "getl2batchstatus", "batchNumber"),
      status,
      statusName,
    };
    if (response.batchNumber.toString() !== batchNumber.toString())
      throw new L2RpcProtocolError(
        "getl2batchstatus",
        `response batchNumber ${response.batchNumber} does not match request ${batchNumber}`,
      );
    if (expectedHash !== undefined) {
      if (r.commitmentHash === undefined)
        throw new L2RpcProtocolError("getl2batchstatus", "missing commitmentHash for exact finality. Use a node that supports commitment status checks.");
      const matches = status === BatchStatus.Unknown || status === BatchStatus.Reverted
        ? r.commitmentHash === null
        : typeof r.commitmentHash === "string" && r.commitmentHash.toLowerCase() === expectedHash;
      if (!matches)
        throw new L2RpcProtocolError("getl2batchstatus", `commitmentHash mismatch for batch ${batchNumber}. Reload the batch and check its commitment before continuing.`);
    }
    return response;
  }

  /** getl2stateroot — latest finalized state root. */
  async getLatestStateRoot(): Promise<string> {
    const result = await this.call("getl2stateroot", [this.chainId]);
    if (typeof result !== "string")
      throw new L2RpcProtocolError("getl2stateroot", "expected string");
    return result;
  }

  /**
   * getl2stateroot at a specific batch height.
   *
   * Returns `null` when the batch is unknown to the node. The zero hash is a legal state
   * root (a genesis batch), so "unknown" must stay distinguishable from "root is zero".
   */
  async getStateRootAt(batchNumber: bigint): Promise<string | null> {
    const result = await this.call("getl2stateroot", [this.chainId, u64Wire(batchNumber, "batchNumber")]);
    if (result === null) return null;
    if (typeof result !== "string")
      throw new L2RpcProtocolError("getl2stateroot", "expected string");
    return result;
  }

  /** getl2withdrawalproof — Merkle proof bytes for a leaf; null if unknown. */
  async getWithdrawalProof(leaf: string): Promise<Uint8Array | null> {
    const result = await this.call("getl2withdrawalproof", [this.chainId, leaf]);
    if (result === null) return null;
    if (typeof result !== "string")
      throw new L2RpcProtocolError("getl2withdrawalproof", "expected hex string");
    return hexToBytes("getl2withdrawalproof", result);
  }

  /** getl2messageproof — Merkle proof bytes for a cross-chain message; null if unknown. */
  async getMessageProof(messageHash: string): Promise<Uint8Array | null> {
    const result = await this.call("getl2messageproof", [this.chainId, messageHash]);
    if (result === null) return null;
    if (typeof result !== "string")
      throw new L2RpcProtocolError("getl2messageproof", "expected hex string");
    return hexToBytes("getl2messageproof", result);
  }

  /** getl1depositstatus — has an L1 deposit (sourceChain, nonce) been consumed? null if untracked. */
  async getDepositStatus(sourceChainId: number, nonce: bigint): Promise<DepositStatusResponse | null> {
    requireU32(sourceChainId, "sourceChainId", true);
    const result = await this.call("getl1depositstatus", [sourceChainId, u64Wire(nonce, "nonce")]);
    if (result === null) return null;
    if (typeof result !== "object")
      throw new L2RpcProtocolError("getl1depositstatus", "expected object response");
    const r = result as Record<string, unknown>;
    // Cross-check the requested sourceChainId matches what the server returned — a
    // misbehaving server returning another chain's deposit would otherwise sail through.
    const respChain = requireU32Value(r.sourceChainId, "getl1depositstatus", "sourceChainId");
    if (respChain !== sourceChainId)
      throw new L2RpcMismatchedChainIdError("getl1depositstatus", sourceChainId, respChain);
    const response: DepositStatusResponse = {
      sourceChainId: respChain,
      nonce: parseU64Wire(r.nonce, "getl1depositstatus", "nonce"),
      consumedOnL2: requireBoolean(r.consumedOnL2, "getl1depositstatus", "consumedOnL2"),
      includedInBatch: r.includedInBatch === null || r.includedInBatch === undefined
        ? null
        : parseU64Wire(r.includedInBatch, "getl1depositstatus", "includedInBatch"),
    };
    if (response.nonce.toString() !== nonce.toString())
      throw new L2RpcProtocolError(
        "getl1depositstatus",
        `response nonce ${response.nonce} does not match request ${nonce}`,
      );
    return response;
  }

  /** getcanonicalasset — L2-side asset hash → L1 asset hash; null if not bridged. */
  async getCanonicalAsset(l2Asset: string): Promise<string | null> {
    const result = await this.call("getcanonicalasset", [l2Asset]);
    if (result === null) return null;
    if (typeof result !== "string")
      throw new L2RpcProtocolError("getcanonicalasset", "expected string");
    return result;
  }

  /** getbridgedasset — L1 asset hash → L2 bridged hash; null if not bridged. */
  async getBridgedAsset(l1Asset: string): Promise<string | null> {
    const result = await this.call("getbridgedasset", [l1Asset, this.chainId]);
    if (result === null) return null;
    if (typeof result !== "string")
      throw new L2RpcProtocolError("getbridgedasset", "expected string");
    return result;
  }

  /** getsecuritylevel — single-dimension §16.2 chain-type label. */
  async getSecurityLevel(): Promise<SecurityLevelResponse> {
    const result = await this.call("getsecuritylevel", [this.chainId]);
    if (typeof result !== "object" || result === null)
      throw new L2RpcProtocolError("getsecuritylevel", "expected object response");
    this.assertChainId(result, "getsecuritylevel");
    const r = result as Record<string, unknown>;
    return {
      chainId: requireU32Value(r.chainId, "getsecuritylevel", "chainId"),
      level: requireEnumValue(r.level, "getsecuritylevel", "level", ALLOWED_SECURITY_LEVELS) as SecurityLevel,
    };
  }

  /** getsecuritylabel — full doc.md §16.2 5-dimension label. */
  async getSecurityLabel(): Promise<SecurityLabelResponse> {
    const result = await this.call("getsecuritylabel", [this.chainId]);
    if (typeof result !== "object" || result === null)
      throw new L2RpcProtocolError("getsecuritylabel", "expected object response");
    this.assertChainId(result, "getsecuritylabel");
    const r = result as Record<string, unknown>;
    const response: SecurityLabelResponse = {
      chainId: requireU32Value(r.chainId, "getsecuritylabel", "chainId"),
      securityLevel: requireEnumValue(r.securityLevel, "getsecuritylabel", "securityLevel", ALLOWED_SECURITY_LEVELS) as SecurityLevel,
      daMode: requireEnumValue(r.daMode, "getsecuritylabel", "daMode", ALLOWED_DA_MODES) as DAMode,
      gatewayEnabled: requireBoolean(r.gatewayEnabled, "getsecuritylabel", "gatewayEnabled"),
      sequencer: requireEnumValue(r.sequencer, "getsecuritylabel", "sequencer", ALLOWED_SEQUENCER_MODELS) as SequencerModel,
      exit: requireEnumValue(r.exit, "getsecuritylabel", "exit", ALLOWED_EXIT_MODELS) as ExitModel,
    };
    if (r.executionProfile !== undefined && r.executionProfile !== null) {
      response.executionProfile = requireString(r.executionProfile, "getsecuritylabel", "executionProfile");
    }
    return response;
  }

  /** getlatestbatchnumber — latest known batch number, or null if no batch is sealed yet. */
  async getLatestBatchNumber(options?: { signal?: AbortSignal }): Promise<bigint | null> {
    const result = await this.call("getlatestbatchnumber", [this.chainId], options?.signal);
    if (typeof result !== "object" || result === null)
      throw new L2RpcProtocolError("getlatestbatchnumber", "expected object response");
    this.assertChainId(result, "getlatestbatchnumber");
    const r = result as Record<string, unknown>;
    if (r.latestBatchNumber === null) return null;
    return parseU64Wire(r.latestBatchNumber, "getlatestbatchnumber", "latestBatchNumber");
  }

  /**
   * Polls `getl2batchstatus` until `batchNumber` reaches `BatchStatus.Finalized`,
   * throwing on timeout, abort signal, or `BatchStatus.Reverted`.
   */
  async waitForBatchFinality(
    batchNumber: bigint,
    options?: { timeoutMs?: number; pollIntervalMs?: number; signal?: AbortSignal },
  ): Promise<BatchStatusResponse> {
    return this.waitForFinality(batchNumber, options);
  }

  /** Wait for the exact encoded batch, including its proof (doc.md §14.1). */
  async waitForCommitmentFinality(
    expected: L2BatchView,
    options?: { timeoutMs?: number; pollIntervalMs?: number; signal?: AbortSignal },
  ): Promise<BatchStatusResponse> {
    const number = expected.batchNumber;
    const hash = await this.commitmentHash(expected, options?.signal);
    return this.waitForFinality(number, options, hash);
  }

  /** Query status with an atomic identity check for a particular encoded batch. */
  async getCommitmentStatus(expected: L2BatchView, options?: { signal?: AbortSignal }): Promise<BatchStatusResponse> {
    const number = expected.batchNumber;
    const hash = await this.commitmentHash(expected, options?.signal);
    return this.readBatchStatus(number, options?.signal, hash);
  }

  private async commitmentHash(expected: L2BatchView, signal?: AbortSignal): Promise<string> {
    if (expected.chainId !== this.chainId)
      throw new L2RpcMismatchedChainIdError("getl2batch", this.chainId, expected.chainId, "batch");
    if (signal?.aborted) throw new L2RpcTransportError("getl2batchstatus", "aborted by caller");
    validateCommitment(expected);
    const subtle = globalThis.crypto?.subtle;
    if (!subtle) throw new L2RpcProtocolError("getl2batchstatus", "exact finality requires Web Crypto");
    const first = await subtle.digest("SHA-256", hexToBytes("getl2batch", expected.encoded));
    const digest = new Uint8Array(await subtle.digest("SHA-256", first));
    return "0x" + Array.from(digest.reverse(), b => b.toString(16).padStart(2, "0")).join("");
  }

  private async waitForFinality(
    batchNumber: bigint, options?: { timeoutMs?: number; pollIntervalMs?: number; signal?: AbortSignal }, expectedHash?: string,
  ): Promise<BatchStatusResponse> {
    const timeoutMs = options?.timeoutMs ?? 120_000;
    const pollIntervalMs = options?.pollIntervalMs ?? 500;
    if (typeof timeoutMs !== "number" || !Number.isFinite(timeoutMs) || timeoutMs <= 0)
      throw new Error(`timeoutMs must be a positive finite number; got ${String(options?.timeoutMs)}`);
    if (typeof pollIntervalMs !== "number" || !Number.isFinite(pollIntervalMs) || pollIntervalMs <= 0)
      throw new Error(`pollIntervalMs must be a positive finite number; got ${String(options?.pollIntervalMs)}`);

    const method = "getl2batchstatus";
    const signal = options?.signal;
    if (signal?.aborted) throw new L2RpcTransportError(method, "aborted by caller");
    if (timeoutMs > 0x7fffffff) throw new RangeError("timeoutMs exceeds the supported timer range");
    const deadline = performance.now() + timeoutMs;
    const controller = new AbortController();
    const onAbort = () => controller.abort();
    signal?.addEventListener("abort", onAbort, { once: true });
    const timer = setTimeout(onAbort, Math.ceil(timeoutMs));
    let lastStatus = "no response";
    try {
      while (!controller.signal.aborted && performance.now() < deadline) {
        const status = await this.readBatchStatus(batchNumber, controller.signal, expectedHash);
        const remaining = deadline - performance.now();
        if (controller.signal.aborted || remaining <= 0) break;
        if (status.status === BatchStatus.Finalized) return status;
        if (status.status === BatchStatus.Reverted)
          throw new L2RpcProtocolError(method, `batch ${batchNumber} reached status Reverted before finality`);
        lastStatus = status.statusName;
        await delayWithSignal(Math.ceil(Math.min(pollIntervalMs, remaining)), controller.signal, method);
      }
    } catch (error) {
      // Only the shared deadline ends the wait quietly. A reply the node already sent,
      // such as a commitment mismatch, keeps its own error even when it arrives late.
      if (!controller.signal.aborted && performance.now() < deadline) throw error;
      if (!(error instanceof L2RpcTransportError)) throw error;
    } finally {
      clearTimeout(timer);
      signal?.removeEventListener("abort", onAbort);
    }
    if (signal?.aborted) throw new L2RpcTransportError(method, "aborted by caller");
    throw new L2RpcTransportError(
      method,
      `batch ${batchNumber} did not reach Finalized within ${timeoutMs}ms (last status ${lastStatus})`,
    );
  }

  private assertChainId(obj: object, method: string): void {
    const r = obj as Record<string, unknown>;
    const responseChainId = requireU32Value(r.chainId, method, "chainId");
    if (responseChainId !== this.chainId)
      throw new L2RpcMismatchedChainIdError(method, this.chainId, responseChainId);
  }

  private async call(method: string, params: unknown[], callerSignal?: AbortSignal): Promise<unknown> {
    if (callerSignal?.aborted) {
      throw new L2RpcTransportError(method, "aborted by caller");
    }
    const id = ++this.nextId;
    const body = JSON.stringify({ jsonrpc: "2.0", method, params, id });

    const controller = new AbortController();
    let timedOut = false;
    const timeoutHandle = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, this.timeoutMs);
    const onCallerAbort = () => controller.abort();
    callerSignal?.addEventListener("abort", onCallerAbort, { once: true });

    let parsed: unknown;
    try {
      const response = await this.fetchImpl(this.endpoint.toString(), {
        method: "POST",
        headers: {
          ...this.defaultHeaders,
          "Content-Type": "application/json",
          Accept: "application/json",
        },
        body,
        redirect: "error",
        signal: controller.signal,
      });

      if (!response.ok) {
        const snippet = await readErrorSnippet(response, 4096, 200);
        throw new L2RpcTransportError(method, `http ${response.status}: ${snippet}`);
      }

      // The body read MUST stay inside the timeout window. Clearing the timer as soon as
      // the response HEADERS arrive left the body read unbounded: a server that sends
      // headers and then stalls (or never finishes the body) could hang the caller
      // forever, and the documented `timeoutMs` would silently not apply. The timer is
      // therefore cleared only after the body has been consumed.
      parsed = await readBoundedJson(response, method, this.timeoutMs);
    } catch (e) {
      if (e instanceof L2RpcTransportError || e instanceof L2RpcProtocolError) throw e;
      const err = e as Error;
      if (err.name === "AbortError") {
        if (callerSignal?.aborted && !timedOut) {
          throw new L2RpcTransportError(method, "aborted by caller");
        }
        throw new L2RpcTransportError(method, `timeout after ${this.timeoutMs}ms`);
      }
      throw new L2RpcTransportError(method, `fetch failed: ${err.message}`);
    } finally {
      clearTimeout(timeoutHandle);
      callerSignal?.removeEventListener("abort", onCallerAbort);
    }

    if (typeof parsed !== "object" || parsed === null) {
      throw new L2RpcProtocolError(method, "non-object response");
    }
    const env = parsed as Record<string, unknown>;
    if (env.jsonrpc !== "2.0") {
      throw new L2RpcProtocolError(method, "response jsonrpc must be '2.0'");
    }
    if (typeof env.id !== "number" || !Number.isSafeInteger(env.id) || env.id !== id) {
      throw new L2RpcProtocolError(method, `response id ${String(env.id)} does not match request id ${id}`);
    }
    if (env.error !== undefined && env.error !== null) {
      // A non-object `error` payload (some proxies relay it as a plain string) must not be
      // flattened into a generic "rpc error" — that erases the server's actual message.
      if (typeof env.error !== "object") {
        throw new L2RpcServerError(method, -32603, String(env.error));
      }
      const err = env.error as Record<string, unknown>;
      const code =
        typeof err.code === "number" &&
        Number.isSafeInteger(err.code) &&
        err.code >= -2147483648 &&
        err.code <= 2147483647
          ? err.code
          : -32603;
      const msg = typeof err.message === "string" ? err.message : "rpc error";
      // Neo's `RpcError.ToJson()` emits a `data` field carrying the error detail (for
      // instance the parameter-validation message). Dropping it loses the only actionable
      // part of the failure.
      const data = typeof err.data === "string" ? err.data : undefined;
      throw new L2RpcServerError(method, code, data ? `${msg} - ${data}` : msg, data);
    }
    if (!Object.prototype.hasOwnProperty.call(env, "result"))
      throw new L2RpcProtocolError(method, "response is missing result");
    return env.result;
  }
}

/* ─────────────────────────── helpers ────────────────────────────── */

function parseBatchView(r: Record<string, unknown>, method: string): L2BatchView {
  return {
    chainId: requireU32Value(r.chainId, method, "chainId"),
    batchNumber: parseU64Wire(r.batchNumber, method, "batchNumber"),
    firstBlock: parseU64Wire(r.firstBlock, method, "firstBlock"),
    lastBlock: parseU64Wire(r.lastBlock, method, "lastBlock"),
    preStateRoot: requireString(r.preStateRoot, method, "preStateRoot"),
    postStateRoot: requireString(r.postStateRoot, method, "postStateRoot"),
    txRoot: requireString(r.txRoot, method, "txRoot"),
    receiptRoot: requireString(r.receiptRoot, method, "receiptRoot"),
    withdrawalRoot: requireString(r.withdrawalRoot, method, "withdrawalRoot"),
    l2ToL1MessageRoot: requireString(r.l2ToL1MessageRoot, method, "l2ToL1MessageRoot"),
    l2ToL2MessageRoot: requireString(r.l2ToL2MessageRoot, method, "l2ToL2MessageRoot"),
    daCommitment: requireString(r.daCommitment, method, "daCommitment"),
    publicInputHash: requireString(r.publicInputHash, method, "publicInputHash"),
    proofType: requireEnumValue(r.proofType, method, "proofType", ALLOWED_PROOF_TYPES) as ProofType,
    proof: requireHexString(r.proof, method, "proof"),
    encoded: requireHexString(r.encoded, method, "encoded"),
  };
}

// Compare the typed response with BatchSerializer's little-endian commitment.
// Decode only the fixed header. The two hex payloads have already passed syntax checks.
function validateCommitment(batch: L2BatchView): void {
  const fixed = 321;
  const encoded = batch.encoded.replace(/^0x/i, "");
  const proof = batch.proof.replace(/^0x/i, "");
  const fail = (field: string): never => {
    throw new L2RpcProtocolError("getl2batch", `encoded commitment does not match ${field}`);
  };
  if (proof.length > 2 * 1024 * 1024 || encoded.length !== fixed * 2 + proof.length) fail("proof length");
  const header = hexToBytes("getl2batch", encoded.slice(0, fixed * 2));
  const view = new DataView(header.buffer, header.byteOffset, fixed);
  if (view.getUint32(0, true) !== batch.chainId || view.getBigUint64(4, true) !== batch.batchNumber)
    fail("chain or batch number");
  if (batch.lastBlock < batch.firstBlock || view.getBigUint64(12, true) !== batch.firstBlock ||
      view.getBigUint64(20, true) !== batch.lastBlock) fail("block range");
  let offset = 28;
  for (const field of [
    "preStateRoot", "postStateRoot", "txRoot", "receiptRoot", "withdrawalRoot",
    "l2ToL1MessageRoot", "l2ToL2MessageRoot", "daCommitment", "publicInputHash",
  ] as const) {
    const hex = batch[field].replace(/^0x/i, "");
    if (hex.length !== 64) fail(field);
    const bytes = hexToBytes("getl2batch", hex);
    for (let i = 0; i < 32; i++) {
      if (bytes[31 - i] !== header[offset++]) fail(field);
    }
  }
  if (header[offset] !== batch.proofType) fail("proof type");
  if (view.getUint32(offset + 1, true) !== proof.length / 2) fail("proof length");
  const payload = encoded.slice(fixed * 2);
  if (payload !== proof && payload.toLowerCase() !== proof.toLowerCase()) fail("proof bytes");
}

function parseU64Wire(value: unknown, method: string, field: string): bigint {
  if (typeof value === "string" && /^(0|[1-9][0-9]*)$/.test(value)) {
    const parsed = BigInt(value);
    if (parsed <= 0xffff_ffff_ffff_ffffn) return parsed;
  }
  throw new L2RpcProtocolError(method, `field ${field} must be a canonical decimal u64 string`);
}

function requireU32Value(value: unknown, method: string, field: string): number {
  if (typeof value !== "number" || !Number.isInteger(value) || value < 0 || value > 0xffff_ffff)
    throw new L2RpcProtocolError(method, `field ${field} must be a u32`);
  return value;
}

function requireU8Value(value: unknown, method: string, field: string): number {
  if (typeof value !== "number" || !Number.isInteger(value) || value < 0 || value > 0xff)
    throw new L2RpcProtocolError(method, `field ${field} must be a byte`);
  return value;
}

function requireBoolean(value: unknown, method: string, field: string): boolean {
  if (typeof value !== "boolean")
    throw new L2RpcProtocolError(method, `field ${field} must be a boolean`);
  return value;
}

/**
 * Validate that a byte is a member of the given enum.
 *
 * The `.NET` reference SDK range-checks every enum dimension it decodes; the TypeScript SDK
 * used a bare `as` cast, which is a COMPILE-TIME-only assertion. A server that returned an
 * out-of-range byte would therefore produce a value that the SDK's own type declaration
 * claims is valid but no enum member describes — and the caller's `switch` would silently
 * fall through to `default`.
 */
function requireEnumValue<T extends number>(
  value: unknown,
  method: string,
  field: string,
  allowed: readonly T[],
): T {
  const byte = requireU8Value(value, method, field);
  if (!allowed.includes(byte as T))
    throw new L2RpcProtocolError(
      method,
      `field ${field} must be one of [${allowed.join(", ")}], got ${byte}`,
    );
  return byte as T;
}

const ALLOWED_SECURITY_LEVELS = [0, 1, 2, 3, 4] as const;
const ALLOWED_DA_MODES = [0, 1, 2, 3, 255] as const;
const ALLOWED_SEQUENCER_MODELS = [0, 1, 2] as const;
const ALLOWED_EXIT_MODELS = [0, 1, 2] as const;
const ALLOWED_BATCH_STATUSES = [0, 1, 2, 3, 4] as const;
const ALLOWED_PROOF_TYPES = [0, 1, 2, 3] as const;
const MAX_RESPONSE_BYTES = 16 * 1024 * 1024;

async function readErrorSnippet(
  response: Response,
  maxBytes: number,
  maxChars: number,
): Promise<string> {
  if (response.body && typeof response.body.getReader === "function") {
    const reader = response.body.getReader();
    const chunks: Uint8Array[] = [];
    let total = 0;
    try {
      while (total < maxBytes) {
        const { done, value } = await reader.read();
        if (done) break;
        if (value && value.byteLength > 0) {
          const remaining = maxBytes - total;
          const slice = value.byteLength <= remaining ? value : value.subarray(0, remaining);
          chunks.push(slice);
          total += slice.byteLength;
          if (total >= maxBytes) {
            await reader.cancel().catch(() => undefined);
            break;
          }
        }
      }
    } finally {
      reader.releaseLock();
    }
    const merged = new Uint8Array(total);
    let offset = 0;
    for (const chunk of chunks) {
      merged.set(chunk, offset);
      offset += chunk.byteLength;
    }
    const decoded = new TextDecoder().decode(merged);
    return decoded.length <= maxChars ? decoded : decoded.slice(0, maxChars);
  }
  const text = typeof response.text === "function" ? await response.text() : "";
  return text.length <= maxChars ? text : text.slice(0, maxChars);
}

async function readBoundedJson(
  response: Response,
  method: string,
  timeoutMs: number,
): Promise<unknown> {
  const contentLengthRaw = response.headers?.get?.("content-length");
  if (contentLengthRaw !== null && contentLengthRaw !== undefined) {
    const declared = Number(contentLengthRaw);
    if (Number.isFinite(declared) && declared > MAX_RESPONSE_BYTES) {
      throw new L2RpcProtocolError(method, `response exceeds ${MAX_RESPONSE_BYTES} bytes`);
    }
  }

  let text: string;
  if (response.body && typeof response.body.getReader === "function") {
    const reader = response.body.getReader();
    const chunks: Uint8Array[] = [];
    let total = 0;
    try {
      while (true) {
        const { done, value } = await reader.read();
        if (done) break;
        if (value) {
          total += value.byteLength;
          if (total > MAX_RESPONSE_BYTES) {
            await reader.cancel().catch(() => undefined);
            throw new L2RpcProtocolError(method, `response exceeds ${MAX_RESPONSE_BYTES} bytes`);
          }
          chunks.push(value);
        }
      }
    } catch (e) {
      if (e instanceof L2RpcProtocolError) throw e;
      const err = e as Error;
      if (err.name === "AbortError") {
        throw new L2RpcTransportError(method, `timeout after ${timeoutMs}ms`);
      }
      throw new L2RpcTransportError(method, `read failed: ${err.message}`);
    }
    const merged = new Uint8Array(total);
    let offset = 0;
    for (const chunk of chunks) {
      merged.set(chunk, offset);
      offset += chunk.byteLength;
    }
    text = new TextDecoder().decode(merged);
  } else if (typeof response.text === "function") {
    try {
      text = await response.text();
    } catch (e) {
      const err = e as Error;
      if (err.name === "AbortError") {
        throw new L2RpcTransportError(method, `timeout after ${timeoutMs}ms`);
      }
      throw new L2RpcTransportError(method, `read failed: ${err.message}`);
    }
    if (text.length === 0 && typeof response.json === "function") {
      try {
        return await response.json();
      } catch (e) {
        const err = e as Error;
        if (err.name === "AbortError") {
          throw new L2RpcTransportError(method, `timeout after ${timeoutMs}ms`);
        }
        throw new L2RpcProtocolError(method, `parse error: ${err.message}`);
      }
    }
    if (new TextEncoder().encode(text).byteLength > MAX_RESPONSE_BYTES) {
      throw new L2RpcProtocolError(method, `response exceeds ${MAX_RESPONSE_BYTES} bytes`);
    }
  } else {
    try {
      return await response.json();
    } catch (e) {
      const err = e as Error;
      if (err.name === "AbortError") {
        throw new L2RpcTransportError(method, `timeout after ${timeoutMs}ms`);
      }
      throw new L2RpcProtocolError(method, `parse error: ${err.message}`);
    }
  }

  try {
    return JSON.parse(text);
  } catch (e) {
    throw new L2RpcProtocolError(method, `parse error: ${(e as Error).message}`);
  }
}

function requireString(value: unknown, method: string, field: string): string {
  if (typeof value !== "string")
    throw new L2RpcProtocolError(method, `field ${field} must be a string`);
  return value;
}

function requireHexString(value: unknown, method: string, field: string): string {
  const text = requireString(value, method, field);
  const clean = /^0x/i.test(text) ? text.slice(2) : text;
  if (clean.length % 2 !== 0 || !/^[0-9a-fA-F]*$/.test(clean))
    throw new L2RpcProtocolError(method, `field ${field} must be an even-length hex string`);
  return text;
}

function hexToBytes(method: string, hex: string): Uint8Array<ArrayBuffer> {
  const clean = /^0x/i.test(hex) ? hex.slice(2) : hex;
  if (clean.length % 2 !== 0 || !/^[0-9a-fA-F]*$/.test(clean))
    throw new L2RpcProtocolError(method, `invalid hex string: ${hex}`);
  const bytes = new Uint8Array(clean.length / 2);
  for (let i = 0; i < bytes.length; i++) {
    bytes[i] = parseInt(clean.substring(i * 2, i * 2 + 2), 16);
  }
  return bytes;
}

function requireU32(value: number, name: string, allowZero: boolean): number {
  if (!Number.isInteger(value) || value < (allowZero ? 0 : 1) || value > 0xffff_ffff)
    throw new L2RpcProtocolError("<arg>", `${name} must be a ${allowZero ? "" : "non-zero "}u32`);
  return value;
}

/**
 * Encode a u64 argument for the wire.
 *
 * The runtime type check is load-bearing, not defensive noise: `bigint` is a TypeScript-only
 * annotation, and plain-JS consumers (the package's `main` entry is `dist/index.js`) can
 * pass a `number`. A `number` above 2^53 has already lost precision by the time it arrives,
 * and `value.toString()` would emit the truncated double — silently asking the server for
 * the wrong batch. The `bigint < 0n` / `bigint > MAX` comparisons do NOT catch this, because
 * JS defines mixed number/BigInt relational comparisons as well-defined rather than throwing.
 */
function u64Wire(value: unknown, name: string): string {
  if (typeof value !== "bigint")
    throw new L2RpcProtocolError(
      "<arg>",
      `${name} must be a bigint (a JS number above 2^53 loses precision; use BigInt)`,
    );
  if (value < 0n || value > 0xffff_ffff_ffff_ffffn)
    throw new L2RpcProtocolError("<arg>", `${name} must be a u64`);
  return value.toString();
}

function delayWithSignal(ms: number, signal: AbortSignal | undefined, method: string): Promise<void> {
  if (signal?.aborted) {
    return Promise.reject(new L2RpcTransportError(method, "aborted by caller"));
  }
  return new Promise((resolve, reject) => {
    const onAbort = () => {
      clearTimeout(handle);
      reject(new L2RpcTransportError(method, "aborted by caller"));
    };
    const handle = setTimeout(() => {
      signal?.removeEventListener("abort", onAbort);
      resolve();
    }, ms);
    signal?.addEventListener("abort", onAbort, { once: true });
  });
}
