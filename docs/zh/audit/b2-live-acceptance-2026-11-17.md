# B-2 小规模真网验收清单 — 2026-11-17

## 范围与状态

本清单用于在**隔离的 Neo N3 测试网／已审阅私网**上验收强制包含的正数原生 GAS 费用、完整交易边界、RPC／CLI 资源行为和节点恢复。它是人工执行与留证程序，不是已经完成的真网证据，也不关闭 B-2、G-3、G-4、G-6 或 G-7。

- 本次只编写清单并运行本地测试；未广播交易、未部署、未使用资金、未触发 CI、未运行真实 SP1／Gateway 证明。
- 不使用主网资金。不得在共用测试网上实施洪泛、并发压力或超过预算的测试。
- 真实证明不属于本清单；B-2 费用验收不能替代 G-5 的候选 commit 发布门禁。
- 起始代码基线为 `3f8a0f4ffc2dc22c1f0377623f4565baee4166c3`，后续验收必须记录实际候选 commit，不得沿用此基线冒充候选证据。

## 1. 执行前冻结与资源预算

- [ ] 记录主仓库 commit、全部子模块 commit、链 ID、网络 magic、RPC 域名、RollupHub／SharedBridge 哈希和部署报告路径。任何 dirty 子模块都必须先审阅并明确排除或纳入，不能宣称工作区干净。
- [ ] 记录 RollupHub NEF／manifest、编译器、native executor、ELF／VK 的精确哈希；与部署 readback 不一致即停止。
- [ ] 使用隔离的低余额测试账户和单独 RPC 配额；记录负责人、批准的最大 GAS 支出、最大广播数、并发度、持续时间和截止时间。密钥只通过已审阅的钱包／HSM 边界使用，不写入日志或本清单。
- [ ] 初始烟雾预算固定为**并发 1、最多 8 笔成功付费入列、最长 10 分钟**。这是防跑飞的初始上限，不是生产能力或吞吐结论。
- [ ] 扩展负载前单独批准目标速率、总交易数、RPC 速率限制和费用上限；一次只提高一个维度。禁止自动重试未知广播结果，禁止把本地 mock／占位负载输出作为真网压力证据。
- [ ] 预先同意停止条件：哈希／网络／chain ID 不符、非预期扣款、nonce／txHash 不符、节点状态不连续、无法判定广播结果、连续两次 RPC 传输失败、任何预算达到上限或观测到影响其他用户。

## 2. 只读预检（不广播）

- [ ] 确认 RPC 返回已批准的网络 magic，RollupHub `getFee` 等于批准的**正整数 datoshi**。合约默认 0 不能通过此验收。
- [ ] 用 `neo-hub-deploy deploy-testnet --dry-run` 复核候选部署计划时必须提供 `--expected-network`、明确 `--forced-inclusion-fee`、治理和 VK／replay-domain 参数。dry-run 只验证计划，不能代替已部署合约的 `getFee` readback。
- [ ] 记录付款账户、RollupHub 原生 GAS 余额和当前队列 head／tail。所有余额以 datoshi 整数保存，不使用浮点 GAS 金额对账。
- [ ] 用已审阅 signer 构造 `RollupHub.EnqueueForcedTransaction(chainId, encodedTx, txHash)` 的外层调用；强制包含使用 Neo 的单 SHA-256 未签名交易标识，不能换成普通双 SHA-256 消息摘要。
- [ ] 先模拟再广播。模拟必须 HALT，sender witness 满足合约要求；嵌套 GAS 支付按已审阅 Neo 钱包规则使用足够 witness scope。记录完整外层交易字节长度、system fee、network fee 和 VM gas，不只记录内层执行 gas。
- [ ] 对外层交易执行 Neo core 的 **102400-byte** 上限检查。内层 encoded tx 可达 102400 bytes，不代表加上外层参数、witness 和签名后仍可广播；装不下时保留失败证据，不得偷偷缩小样本后宣称边界通过。

## 3. 有资金正例与原子回滚

- [ ] 广播一笔最小有效交易，保存外层 txHash、应用日志和返回 nonce；等待目标 finality depth 后读取 `getForcedInclusion(chainId, nonce)`，逐字节核对 sender、txHash、完整 canonical entry 和 deadline。
- [ ] 对账 RollupHub 原生 GAS 余额增量恰为 `getFee`；sender 的总变化另外包含该系统费和网络费，三者分别记录，不能混入“合约收费”一项。
- [ ] 确认事件 `(chainId, nonce, sender, txHash)` 与队列存储一致，且 nonce 只推进一次。同一已知 txHash 的查询幂等；对结果未知的广播先查交易／队列，不直接重发。
- [ ] 分别验证空交易、102401-byte 交易、错误 txHash、错误／未激活 chainId、未授权 GAS 付款均被 FAULT 拒绝；失败后队列 head／tail、目标 nonce、RollupHub 费用余额均不推进。
- [ ] 65475／65476-byte entry 分界和 102400-byte 内层交易沿用本地真实 NeoVM 证据。真网最大样本只有在外层大小、模拟 gas、费用及预算全部通过时才允许执行；否则标为未验收而不是通过。

## 4. RPC／CLI 与节点恢复

- [ ] 通过实际运营方 RPC／CLI 路径执行以上预检和入列，不仅调用测试桩。记录请求大小限制、响应时延、超时、429／5xx、RPC 错误及节点资源观测；不在本清单中虚构统一性能阈值。
- [ ] 先按初始预算串行执行；如需持续负载，必须使用独立批准的速率和时长，保留原始时间序列与汇总，区分成功、FAULT、传输未知和客户端取消。
- [ ] 在安全的测试时点重启 batcher／消息来源进程，验证 finalized cursor hash、未消费 nonce 重新物化、committed artifacts 消费对账及连续 L2 block checkpoint。不得删除事件库来制造“恢复成功”。
- [ ] 对持久化前后故障分别留证：返回前失败可释放重试；返回后确认失败必须幂等重试同一 canonical batch。恢复扫描目前随历史线性增长，本清单不做大规模启动性能声明。
- [ ] 任一消息缺失、重复槽位、状态根断链、cursor 错链或 unknown-outcome 重复广播均立即停止并保持证据。

## 5. 留证与关闭判定

每个用例保存脱敏 JSON 和原始日志哈希，至少包含：

```json
{
  "commit": "<exact-candidate-commit>",
  "networkMagic": "<expected-network>",
  "chainId": "<l2-chain-id>",
  "rollupHub": "<contract-hash>",
  "case": "<named-case>",
  "outerTxHash": "<transaction-hash-or-null>",
  "nonce": "<queue-nonce-or-null>",
  "feeReadbackDatoshi": "<integer>",
  "outerTxBytes": "<integer>",
  "systemFeeDatoshi": "<integer>",
  "networkFeeDatoshi": "<integer>",
  "vmState": "<HALT-or-FAULT>",
  "finalityObserved": false,
  "balanceDeltaDatoshi": "<integer-or-null>",
  "logSha256": "<sha256>"
}
```

不得写入 WIF、私钥、bearer token、完整钱包文件或 RPC 凭据。交易哈希不是私密密钥，但证据目录仍按运营方访问控制保存。

B-2 只有在以下事项全部完成并签核后才能关闭：正数 fee readback；真实付款与余额对账；负例原子回滚；外层交易边界判定；经批准的真实 RPC／CLI 持续负载结果；重启与未知结果处置；精确候选 commit 和完整日志／哈希留证。本清单自身以及本地单元测试均不表示这些事项已完成。

## 本地先行门禁

在 Windows PowerShell 的仓库根目录运行：

```powershell
dotnet test tests/Neo.L2.Messaging.UnitTests/Neo.L2.Messaging.UnitTests.csproj --no-restore -p:NuGetAudit=false --nologo
dotnet test tests/Neo.L2.Bridge.UnitTests/Neo.L2.Bridge.UnitTests.csproj --no-restore -p:NuGetAudit=false --nologo
dotnet test tests/Neo.Plugins.L2Batch.UnitTests/Neo.Plugins.L2Batch.UnitTests.csproj --no-restore -p:NuGetAudit=false --nologo
```

2026-11-17 本地已验证预留但未确认的来源在进程重建后可恢复：Messaging **74/74**、Bridge **106/106**。该结果不替代真网重启、有资金或持续负载证据。
