import {
  DAMode, ExitModel, L2RpcClient, L2RpcServerError, L2RpcTransportError,
  ProofType, SecurityLevel, SequencerModel,
} from "../typescript/src/index.js";
import { activeStatus, audit, chainId, depositCommand, depositStatus, faucetPlan, stateRoot, unsigned, withdrawal } from "./explorer.js";

function element<T extends HTMLElement = HTMLElement>(id: string) {
  return document.getElementById(id) as T;
}
const value = (id: string) => element<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>(id).value;
const chain = () => chainId(value("chain-id"));
const actions = new Map<string, AbortController>();

function connect(signal: AbortSignal) {
  const endpoint = value("endpoint").trim();
  if (endpoint.includes("#")) throw new Error("Remove the fragment from the RPC endpoint.");
  return new L2RpcClient({
    endpoint, chainId: chain(),
    fetch: (url, init) => fetch(url, {
      ...init, signal: init?.signal ? AbortSignal.any([signal, init.signal]) : signal,
    }),
  });
}

function display(tab: string, message: string, state = "") {
  const output = element(tab + "-output");
  output.textContent = message;
  output.dataset.state = state;
  output.hidden = !message;
  element(tab + "-cancel").hidden = state !== "busy";
}

function offerCopy(tab: string, commands: Record<string, string>) {
  const row = element(tab + "-copy");
  const feedback = document.createElement("span");
  feedback.setAttribute("role", "status");
  for (const [label, command] of Object.entries(commands)) {
    const button = document.createElement("button");
    button.type = "button";
    button.textContent = label;
    button.onclick = async () => {
      try {
        await navigator.clipboard.writeText(command);
        feedback.textContent = "Copied.";
      } catch {
        feedback.textContent = "Clipboard unavailable. Select the command above to copy it.";
      }
    };
    row.append(button);
  }
  row.append(feedback);
  row.hidden = false;
}

function reset(tab: string, message = "") {
  actions.get(tab)?.abort();
  actions.delete(tab);
  display(tab, message);
  const copies = document.getElementById(tab + "-copy");
  if (copies) {
    copies.hidden = true;
    copies.replaceChildren();
  }
  if (tab === "explore") {
    element("batch-data").hidden = true;
    element("batch-json").textContent = "";
  }
}

type Action = (signal: AbortSignal) => Promise<string> | string;

async function run(tab: string, action: Action) {
  reset(tab);
  const controller = new AbortController();
  const signal = controller.signal;
  actions.set(tab, controller);
  display(tab, "Waiting for the node…", "busy");
  try {
    const result = await action(signal);
    if (!signal.aborted) display(tab, result, "done");
  } catch (error) {
    if (signal.aborted) return;
    let message = error instanceof Error ? error.message : String(error);
    if (error instanceof L2RpcTransportError)
      message += "\nCheck the endpoint, the node’s CORS settings and the page’s HTTPS requirements.";
    display(tab, message, "error");
  } finally {
    if (!signal.aborted) actions.delete(tab);
  }
}

const tabs = document.querySelectorAll<HTMLButtonElement>("nav button");
for (const button of tabs) {
  const tab = button.dataset.tab!;
  button.onclick = () => {
    for (const item of tabs) {
      item.setAttribute("aria-pressed", String(item === button));
      element("tab-" + item.dataset.tab).hidden = item !== button;
    }
  };
  element(tab + "-cancel").onclick = () => reset(tab, "Request cancelled.");
  element("tab-" + tab).oninput = () => reset(tab);
}
element("config").oninput = () => {
  for (const button of tabs) reset(button.dataset.tab!);
};

function submit(id: string, tab: string, action: Action) {
  element(id).onsubmit = event => {
    event.preventDefault();
    void run(tab, action);
  };
}

async function exploreBatch(signal: AbortSignal, latest: boolean) {
  const client = connect(signal);
  let number: bigint | null;
  if (latest) {
    try {
      number = await client.getLatestBatchNumber();
    } catch (error) {
      if (error instanceof L2RpcServerError && error.code === -32601)
        throw new Error("This node cannot report the latest batch. Enter a batch number instead.");
      throw error;
    }
  } else number = unsigned(value("explore-batch"), "a batch number");
  if (number === null) return "No sealed batches on this chain yet.";
  const batch = await client.getBatch(number);
  if (!batch) return `Batch #${number} is unavailable on chain ${client.chainId}.`;
  const before = stateRoot(batch.preStateRoot);
  const after = stateRoot(batch.postStateRoot);
  const status = await activeStatus(client, batch, signal);
  signal.throwIfAborted();
  element<HTMLInputElement>("explore-batch").value = number.toString();
  const details = element<HTMLDetailsElement>("batch-data");
  details.hidden = false;
  details.open = false;
  element("batch-json").textContent = JSON.stringify(batch, (_, v) => typeof v === "bigint" ? String(v) : v, 2);
  return [
    `Batch #${number}   ·   ${status.statusName}   ·   ${ProofType[batch.proofType]}`,
    `Chain ${batch.chainId}   ·   Blocks ${batch.firstBlock}–${batch.lastBlock}`,
    "", "Pre-state root", before, "Post-state root", after, "Withdrawal root", batch.withdrawalRoot,
  ].join("\n");
}

submit("batch-form", "explore", signal => exploreBatch(signal, false));
element("latest").onclick = () => run("explore", signal => exploreBatch(signal, true));
element("root").onclick = () => run("explore", async signal =>
  "Latest finalized state root\n" + stateRoot(await connect(signal).getLatestStateRoot()));
element("label").onclick = () => run("explore", async signal => {
  const r = await connect(signal).getSecurityLabel();
  return [
    `Chain ${r.chainId}   ·   ${SecurityLevel[r.securityLevel]}`,
    `Data availability   ${DAMode[r.daMode]}`,
    `Gateway             ${r.gatewayEnabled ? "Enabled" : "Disabled"}`,
    `Sequencer           ${SequencerModel[r.sequencer]}`,
    `Exit model          ${ExitModel[r.exit]}`,
    ...(r.executionProfile ? [`Execution profile   ${r.executionProfile}`] : []),
  ].join("\n");
});

element("bridge-task").onchange = () => {
  reset("bridge");
  for (const form of document.querySelectorAll("#tab-bridge form"))
    (form as HTMLFormElement).hidden = form.id !== value("bridge-task");
};
submit("track", "bridge", signal =>
  depositStatus(connect(signal), value("bridge-deposit-source"), value("bridge-deposit-nonce")));
submit("withdrawal", "bridge", signal =>
  withdrawal(connect(signal), value("withdrawal-batch"), value("withdrawal-leaf"), value("withdrawal-root")));
submit("deposit", "bridge", () => {
  const command = depositCommand(chain(), value("bridge-hash"), value("bridge-deposit-asset"),
    value("bridge-deposit-recipient"), value("bridge-deposit-amount"));
  offerCopy("bridge", { "Copy deposit command": command });
  return command;
});

function faucet(record: boolean) {
  const plan = faucetPlan(chain(), value("faucet-bridge"), value("faucet-asset"), value("faucet-recipient"));
  let note = "No reminder on this device.";
  try {
    const last = Number(localStorage.getItem(plan.key));
    const now = Date.now();
    const remaining = Math.ceil((last + 3_600_000 - now) / 1000);
    if (remaining > 0 && remaining <= 3600) note = `Local reminder   ${remaining} seconds remaining.`;
    else if (record) {
      localStorage.setItem(plan.key, String(now));
      note = "One-hour reminder saved on this device. No request sent.";
    }
  } catch {
    note = "Browser storage unavailable. Check the operator journal.";
  }
  offerCopy("faucet", { "Copy status command": plan.status, "Copy drip command": plan.drip });
  return [note, "", "Check the journal", plan.status, "", "Prepare a drip", plan.drip].join("\n");
}
submit("faucet-form", "faucet", () => faucet(false));
element("reminder").onclick = () => run("faucet", () => faucet(true));

submit("audit-form", "audit", signal =>
  audit(connect(signal), value("audit-from"), value("audit-count"), (done, total) => {
    signal.throwIfAborted();
    display("audit", `Checking batch ${done + 1} of ${total}…`, "busy");
  }));
