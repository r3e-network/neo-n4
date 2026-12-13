import { BatchStatus, L2RpcClient, type L2BatchView } from "../typescript/src/index.js";

const MAX_U64 = (1n << 64n) - 1n;

export function unsigned(text: string, field: string, min = 0n, max = MAX_U64): bigint {
  const value = text.trim();
  if (value.length <= max.toString().length && /^(0|[1-9][0-9]*)$/.test(value)) {
    const number = BigInt(value);
    if (number >= min && number <= max) return number;
  }
  throw new Error(`Enter ${field} as a decimal integer from ${min} to ${max} without leading zeros.`);
}

export function chainId(text: string, source = false): number {
  return Number(unsigned(text, source ? "a source chain ID" : "an L2 chain ID", source ? 0n : 1n, 0xffff_ffffn));
}

function hash(text: string, label: string, bytes: number): string {
  const hex = text.toLowerCase().replace(/^0x/, "");
  if (hex.length !== bytes * 2 || !/^[0-9a-f]+$/.test(hex))
    throw new Error(`${label} must contain ${bytes * 2} hexadecimal digits.`);
  return "0x" + hex;
}

function nonzero(text: string, label: string, bytes: number): string {
  const value = hash(text.trim(), label, bytes);
  if (/^0x0+$/.test(value)) throw new Error(`${label} cannot be zero.`);
  return value;
}

export function stateRoot(text: string) {
  return hash(text, "State root", 32);
}

export async function audit(
  client: L2RpcClient, from: string, count: string, progress: (done: number, total: number) => void,
) {
  const start = unsigned(from, "the first batch number");
  const total = Number(unsigned(count, "a batch count", 2n, 1000n));
  const end = start + BigInt(total - 1);
  if (end > MAX_U64) throw new Error("The last batch exceeds the uint64 range.");
  let previous: string | undefined;
  for (let i = 0; i < total; i++) {
    const n = start + BigInt(i);
    progress(i, total);
    const batch = await client.getBatch(n);
    if (batch === null)
      throw new Error(`Audit incomplete. Batch #${n} is unavailable. Checked ${i} of ${total} batches.`);
    const pre = stateRoot(batch.preStateRoot);
    if (previous !== undefined && pre !== previous)
      throw new Error(`Continuity broken at batch #${n}.\n#${n - 1n} post-state  ${previous}\n#${n} pre-state  ${pre}`);
    previous = stateRoot(batch.postStateRoot);
  }
  return `Continuity verified across ${total - 1} consecutive ${total === 2 ? "pair" : "pairs"}.\nBatches #${start} to #${end}\nLast post-state root\n${previous}`;
}

export async function depositStatus(client: L2RpcClient, source: string, nonce: string) {
  const src = chainId(source, true);
  const id = unsigned(nonce, "the deposit nonce");
  // getl1depositstatus names the source only. Bind this endpoint to the destination first.
  await client.getSecurityLevel();
  const result = await client.getDepositStatus(src, id);
  const identity = `Deposit #${id}   Chain ${src} → ${client.chainId}`;
  if (result === null) return `${identity}\nNo record on this L2 yet. Check the L1 receipt before retrying.`;
  return `${identity}\nConsumed on L2   ${result.consumedOnL2 ? "Yes" : "No"}\nIncluded in batch   ${result.includedInBatch ?? "Pending"}`;
}

// Neo renders UInt256 in the reverse order of the bytes stored in the proof.
function displayHash(data: Uint8Array): string {
  let text = "0x";
  for (let i = data.length - 1; i >= 0; i--) text += data[i].toString(16).padStart(2, "0");
  return text;
}

/** Read MerkleProofSerializer framing and verify §11 inclusion with MerkleTree.HashPair. */
export async function verifyProof(proof: Uint8Array, leaf: string, root: string) {
  const header = 48;
  if (proof.length < header) throw new Error("Truncated withdrawal proof.");
  const view = new DataView(proof.buffer, proof.byteOffset, proof.byteLength);
  const index = view.getUint32(32, true);
  const path = view.getBigUint64(36, true);
  const depth = view.getUint32(44, true);
  if (depth > 64 || proof.length !== header + 32 * depth)
    throw new Error("Invalid proof length or depth.");
  if (index > 0x7fff_ffff || path !== BigInt(index) || path >> BigInt(depth))
    throw new Error("Proof index and path are inconsistent.");
  // Snapshot the bounded input before the first asynchronous hash.
  const bytes = new Uint8Array(proof);
  let current = bytes.subarray(0, 32);
  if (displayHash(current) !== leaf) throw new Error("The proof belongs to another withdrawal.");
  if (depth && !globalThis.crypto?.subtle)
    throw new Error("Proof verification needs Web Crypto. Open the explorer over HTTPS or localhost.");
  const pair = new Uint8Array(64);
  for (let i = 0; i < depth; i++) {
    const offset = header + 32 * i;
    const left = (path >> BigInt(i)) & 1n;
    pair.set(current, left ? 32 : 0);
    pair.set(bytes.subarray(offset, offset + 32), left ? 0 : 32);
    const digest = await crypto.subtle.digest("SHA-256", pair);
    current = new Uint8Array(await crypto.subtle.digest("SHA-256", digest));
  }
  if (displayHash(current) !== root) throw new Error("Proof does not match the batch withdrawal root.");
  return { index, depth };
}

export async function activeStatus(client: L2RpcClient, batch: L2BatchView, signal?: AbortSignal) {
  const status = await client.getCommitmentStatus(batch, { signal });
  if (status.status === BatchStatus.Unknown || status.status === BatchStatus.Reverted)
    throw new Error(`Batch #${batch.batchNumber} is no longer available (${status.statusName}). Reload the batch before continuing.`);
  return status;
}

export async function withdrawal(client: L2RpcClient, batchText: string, leafText: string, rootText: string) {
  const number = unsigned(batchText, "the withdrawal batch", 1n);
  const leaf = nonzero(leafText, "Withdrawal leaf", 32);
  const expected = rootText.trim() ? nonzero(rootText, "Expected root", 32) : undefined;
  const batch = await client.getBatch(number);
  if (!batch) throw new Error(`Batch #${number} is unavailable on chain ${client.chainId}.`);
  const root = nonzero(batch.withdrawalRoot, "Batch withdrawal root", 32);
  if (expected && expected !== root) throw new Error("The batch root differs from your expected root.");
  const proof = await client.getWithdrawalProof(leaf);
  if (!proof) throw new Error("No proof available for this withdrawal. Check the leaf and batch.");
  const { index, depth } = await verifyProof(proof, leaf, root);
  const status = await activeStatus(client, batch);
  return [
    `Inclusion verified in batch #${number}. Leaf index ${index}, depth ${depth}.`,
    `L2 status   ${status.statusName}`,
    status.status !== BatchStatus.Finalized ? "Finality is unconfirmed. Wait before claiming." :
      "L2 reports finality. Confirm the L1 commitment and payout status before claiming.",
    expected ? "Matched the supplied withdrawal root" : "Withdrawal root from L2 only",
    root,
  ].join("\n");
}

export function depositCommand(chain: number, bridge: string, asset: string, recipient: string, amount: string) {
  const units = unsigned(amount, "the L1 amount", 1n, (1n << 128n) * 10n ** 18n);
  return `neo-bridge deposit --bridge ${nonzero(bridge, "SharedBridge", 20)} --asset ${nonzero(asset, "L1 asset", 20)}` +
    ` --target-chain ${chain} --recipient ${nonzero(recipient, "L2 recipient", 20)} --amount ${units}`;
}

export function faucetPlan(chain: number, bridgeText: string, assetText: string, recipientText: string) {
  const bridge = nonzero(bridgeText, "SharedBridge", 20);
  const asset = nonzero(assetText, "L1 GAS", 20);
  const recipient = nonzero(recipientText, "L2 recipient", 20);
  const options = `--journal ./faucet-journal --recipient ${recipient}`;
  return {
    key: `neo-n4:faucet:${chain}:${asset}:${recipient}`,
    status: `neo-l2-faucet status ${options} --target-chain ${chain} --asset ${asset}`,
    drip: `neo-l2-faucet drip ${options} --bridge ${bridge} --asset ${asset} --target-chain ${chain} --amount 100000000`,
  };
}
