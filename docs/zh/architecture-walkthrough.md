# 架构导览

> 沿代码库走一圈,把 `doc.md` 各节映射到具体文件。如果你只读一篇架构文档,就读这篇。

## 分层图

<p align="center">
  <img src="../figures/architecture.svg" alt="Neo Elastic Network 架构:L1 NeoHub 锚、可选的 Phase 5 Neo Gateway、N 条弹性 L2 链" width="900">
</p>

## Walk #1:L2 链上一笔交易的一生

<p align="center">
  <img src="../figures/tx-lifecycle.svg" alt="交易生命周期:用户提交 → dBFT 排序 → 批次执行 → 封装 → 证明 → 提交 → L1 验证 → 最终化 → 提款领取,共 9 个阶段" width="900">
</p>

这是热路径。用户提交一笔交易;我们把它从每个组件追到 L1 commit 落地为止。

### 1. 用户提交交易(链下)

用户对 tx 签名,经 RPC 推到 L2 内存池。标准 Neo 流程 —— neo 的 RpcServer 插件处理,
本步无 neo4 代码。

### 2. dBFT 排序器(committee 模式)

`Neo.Plugins.DBFTPlugin` 经 `NativeContract.NEO.GetNextBlockValidators` 选择下一个
区块提议者。**谁能提议**由 L1 上的 `NeoHub.SequencerRegistry` 治理：
`ISequencerCommitteeProvider` 计算目标活跃集合，`neo-stack` 通过治理授权的 L2
原生交易提交，DBFT 只读取 `L2SystemConfigContract` 中已经最终确认的状态。

### 3. 出块 commit 钩子

`Neo.Plugins.L2Batch.L2BatchPlugin` 订阅 `Neo.Ledger.Blockchain.Committed`。每个
已提交区块都追加到 `Neo.L2.Batch.BatchBuilder`。达到 `MaxBlocksPerBatch`、
`MaxTransactionsPerBatch` 或 `MaxBatchAgeMillis` 中任一阈值时封批。

`BatchSealer` 在读取下一笔交易和轮询 L1 前复制当前交易。如果追加区块期间的阈值检查或封批失败，
可重试同一区块。先前区块和 L1 消息预留保持不变。

在安装持久化接收器前配置充值和路由消息。分次调用 `WireL1MessageInbox` 会保留此前绑定的来源。
每个来源的消息在读取下一来源前固定。新批次在封批前失败时，应重试同一区块。
若释放预留失败，插件会同时报告原始错误，并在再次预留前重试清理。
清理进度保存在内存中，同一插件切换分支时仍会保留。

已有封批等待处理时，使用 `TryRetryPendingSealedBatch()`。如果持久化抛出异常，插件会尝试
释放两个来源的预留，重试时仍提交同一批次。如果持久化已成功返回，插件会保留当前分支的
执行后状态根，重试时继续幂等确认消息。更换分支后该状态根失效。重启恢复仍会扫描全部
已提交的批次，插件先核验全部恢复记录，再确认两类消息。充值与路由消息可以使用相同的 nonce。

启动时，结算插件从每个已提交批次中逐条取出消息，交给封批插件核验。即使没有配置路由器，
也会在恢复执行状态前检查重复槽位。内置路由器为每条已恢复调用保留序号和规范摘要，
自定义路由器仍会收到独立的完整快照。只有完整扫描成功后才确认消息。
如果事件标记清理失败，可基于同一份已提交历史重试。先前删除的标记可能已经落盘，
再次删除不存在的键不会产生 RocksDB 写入。扫描时间仍随历史长度增长，
需要保留的调用记录数量也随调用总数增长。

提供方回调可以同步查询插件状态。提交新区块、重试待处理批次或更改配置前，需要先退出回调。
嵌套写入和需要等待当前操作的异步状态查询会抛出 `InvalidOperationException`。检查依赖
.NET 执行上下文在异步调用间传递。独立调用仍会排队。需要在确认后提交新任务时，可使用
`OnBatchSealed` 事件。直接使用 `BatchSealer` 时，调用方须自行串行访问。

没有检查点时，恢复的消息历史必须为空。末区块高度必须在 Neo 区块索引范围内。
即使从区块 0 开始，批次数也不会超过 `LastBlock + 1`。回滚时先核对链 ID、保留的
状态根和检查点，再释放当前批次的预留。

构建器的集合视图只包含读取时已有的记录。要查看后续追加的记录，请重新读取集合属性。
每次读取元素都会取得独立的字节和 Neo 哈希。`SealedBatch` 按已固定的交易顺序一次生成强制收录证明，
对导入的证明则逐条核验它与规范交易树是否一致。

### 4. 批次执行器 + 状态演化

`Neo.L2.Executor.ReferenceBatchExecutor.ApplyBatchAsync`:
- 写入前检查时间线，内置执行器会预先解码整批 Neo 交易。
- 内置执行器搭配真实状态根计算器时，先核验完整前状态根，再在私有快照中应用 L1 消息。
  每笔成功交易的写入都只提交到暂存区，同批后续交易可见。
- 按执行顺序逐笔归并交易根和回执根。提款树与发件箱仅在首次使用时创建，
  缺少对应记录时各自返回独立的零根。
- 计算 `postStateRoot` 前冻结暂存区。确认完整前状态未变后一次提交整批结果。
  冲突时丢弃暂存变更并释放本批 nonce。自定义执行器自行负责状态与提交边界。

证明边界文档化于 [`src/Neo.L2.Executor/SPEC.md`](../../src/Neo.L2.Executor/SPEC.md)。
该契约外的一切(P2P、RPC、内存池、插件、日志、钱包、磁盘 DB)**不**被证明。

### 5. 从封批到持久化见证

`L2BatchPlugin` 将 `SealedBatch` 交给 `L2SettlementPlugin.PersistAsync`。
`CanonicalSettlementPipeline` 核对前序批次和创世根，执行批次并发布规范的 DA 负载。
回执校验成功后，流水线持久化不可变的见证记录并回读验证。SP1 使用同一份见证提交执行状态，
提交成功后才向调用方返回后状态根。

执行前，管线先编码规范载荷，核对本链历史中已提交的 L1 消息。充值和调用可以使用相同序号。
同类型、同序号的消息即使更换载荷也不能再次进入新批次。原批次的精确重试仍可完成中断的
状态提交。独立 DA 恢复读回载荷后，在执行前核对相同的消息槽位。

对强制交易，索引仅保存上一个已提交区间的末尾序号。新的非空区间必须从更大的序号开始。
没有强制交易的批次不改变该值。`ForcedQueueBinding` 检查批内连续性，L1 按 §15.4 校验真实
队首和交易哈希。回滚后仅保留未撤回分支的记录，替代批次可重新纳入已撤回的交易。

启动时随历史扫描建立内存索引。内置内存库和 RocksDB 在同一写锁下核对历史版本、写入见证和
排序索引。回读验证成功后，管线增量更新消息索引。回滚或外部写入会使缓存的版本失效。
若历史在发布期间变化，应按保留的分支重试。此时 DA 可能已收到载荷。无法报告历史版本的
存储需要在每次提交时重新扫描，并由调用方自行串行化外部写入。

恢复检查点时，管线在同一次扫描中读取链头、存款和入站消息。扫描结束时检查是否有待完成的
回滚，在线恢复还会在读取 L1 状态根后再次核对历史版本。版本变化时整轮结果作废，包括尚未
确认的调用。累计八轮扫描都不稳定时，本次请求失败。即使存储无法提供版本，待完成的回滚
也会阻止发布恢复结果。L1 回滚批次时，内存库与 RocksDB 在写锁下核对扫描时的版本，
再将回滚分支归档。其他写入方追加的批次会使原回滚请求失效。

重启时若有未完成的回滚，节点从同一创世根开始，依次核验保留历史及归档的后继批次。
未接入批处理器或 RPC 存储时也要核验。见证缺失、消息重复、强制交易区间无效或批处理器
缺少所需的恢复能力时，在恢复执行状态前停止。每次回滚回调后重新核对标记和版本。
内存库与 RocksDB 以 `PW` 公共前缀的版本为依据，在同一次原子写入中核对版本并移除
回滚标记和后继清单。该前缀下的其他写入也可能导致重试。

开始修复执行状态后，若检测到历史变化，恢复会中止。等写入方完成后再发起恢复。已完成的回调
可能再次执行，需要具备幂等性。存储若无法报告版本，调用方须在恢复全程协调外部写入。
只有历史版本与上次恢复一致时，RPC 存款索引才能跳过重放。

### 6. 证明模式

配置的 `IL2Prover` 读取已提交的见证。证明清单将证明字节绑定到记录哈希、公共输入、证明系统与验证密钥。

- **Stage 0（多签）** 收集验证人对规范公共输入的签名。
- **Stage 1（乐观证明）** 目前仅适合本地实验。`doc.md` §3.2 的兼容表允许部分安全等级使用
  乐观证明，但当前 `RollupHub.SubmitBatchCore` 尚未接入挑战窗口，会明确拒绝这类批次。
  配置兼容不能视为已经可部署。详见[实现审查](audit/architecture-iteration-2026-09-07-wave2.md)。
- **Stage 2(ZK):** `Sp1SettlementExecutionStack` 从执行到证明固定同一个
  `Sp1StatefulNeoVmV1` semantic。排序器调用 SHA-256 锁定的 host-native
  `neo-zkvm-executor`，校验规范 `NEO4EXR1` 和持久化见证后原子提交完整后状态；随后
  `bridge/neo-zkvm-host` 运行 `prove-batch daemon --watch <queue-dir>`，在 SP1 RISC-V
  guest 内用相同 `neo-execution-core` + vendored `neo-vm-rs` runtime 重新执行。
  `external/neo-riscv-vm` 与 `Neo.L2.Executor.RiscV` 是独立的 PolkaVM
  profile（由 `--executor riscv` 选择、以 `vm: "neovm2-riscv"` 标注，而不是由
  `ChainMode` 取值选择），不能被静默当作同一 SP1 semantic；该路径只有接上匹配
  proof profile 后才能声明 validity。`MockRiscVProver` 仍只供进程内测试。

证明者输出进入 `L2BatchCommitment.Proof`,带匹配的 `ProofType`。

### 7. 提交到 L1

`CanonicalSettlementBroadcast.cs` 对 ZK 和多签批次选择原子提交并终局化。
`RpcSettlementClient` 通过配置的签名委托调用 `RollupHub.submitAndFinalizeBatchV2`
或单独提交的 `submitBatchV2`。两者都接收承诺字节、L1 消息哈希、区块上下文哈希和强制纳入数量。
`BatchSerializer.Encode` 写入 321 字节定长部分，其中包含证明长度，后接变长证明字节。

后台对账合并请求时记录最高批次号。若还有批次等待处理，提交后会额外查询一次 L1 状态。
只有核验前一批已终局，才会继续提交下一批。若队首尚未解决，本轮扫描就会停止。
L1 状态推进后可调用 `ReconcileAsync` 再次检查。

### 8. L1 验证与终局

`RollupHub` 核验注册和启用状态、暂停标志、批次顺序、区块连续性、前状态根、证明类型、
DA 承诺和公共输入哈希，并调用已配置验证器的 `verifyProof`。原子终局会记录新的规范状态根与终局批次号。
单独提交的批次可能仍处于 Pending。收到交易哈希本身不能证明批次已终局。

生产对账通过 `RpcPendingBatchFinalizer` 完成已验证但仍为 `Pending` 的 ZK 或多签批次。
本地见证必须与链上承诺匹配，证明字节使用链上原值。在同一笔交易中先检查状态，再调用
`submitAndFinalizeBatchV2`，由 RollupHub 逐字节核对承诺。即使其他进程先行终结，
本地仍须回读状态和承诺，核对通过后才推进进度。

`LockGovernance` 生效后，所有者无法单独回滚批次。治理操作受已配置的控制器约束，
`ExecuteGovernanceProposal` 核对获批操作和提案 ID。回滚不能越过 Gateway 已发布的批次范围。

### 9. 提款领取

每批提款只允许一条来源 L2。`WithdrawalTree` 在写入前检查来源链、发起合约、收发账户、
两端资产及 L1 到账金额。地址和资产哈希必须非零，金额必须为正，无符号编码最多 64 字节。
发布带原始提款记录的终局证明时执行相同检查。同一发送方在批内不能重复使用序号，
即使金额或收款人发生变化。不同发送方可使用相同序号。封批后，提款树和证明索引固定。

Neo 提前加载 `L2BridgePlugin` 时，如果链号尚未配置，临时处理器不能处理充值或暂存提款。
首次配置 L2 后，插件会替换两个处理器。重载同一条链时保留它们的状态。
显式配置链 0、改成另一条链或接入链号不符的充值来源都会被拒绝。

`WithdrawalProcessor` 还会核对已注册的资产映射，并在实例存续期间记录已封批的发送方和序号。
自定义执行器负责验证授权、销毁映射的 L2 资产，并持久化跨批次和重启后所需的防重放状态。

`SharedBridge` 重算提款叶并核对资产映射。批次包含多个提款叶时使用 `FinalizeWithdrawalWithProof`，
由桥调用 `RollupHub.VerifyWithdrawalLeafWithProof`，按批次号、叶哈希、兄弟节点和叶索引核验。
直接核验单叶的接口要求叶哈希等于终局根。

## Walk #2:经强制纳入抗审查

<p align="center">
  <img src="../figures/forced-inclusion.svg" alt="用户在 L1 提交强制交易。任何人都能记录逾期，暂停与罚没分别需要授权。" width="900">
</p>

`doc.md` §15.4 + §17 写明了抗审查设计。具体怎么走:

### 1. 用户在 L1 上传强制 tx

<p align="center">
  <img src="../figures/architecture/forced-inclusion-step1.svg" alt="RollupHub 登记强制交易，批次生成器按队列顺序纳入交易。" width="900">
</p>

生产 spam control 只接受 Neo N3 原生 GAS。合约在 fee transfer 前写入 nonce 与 entry，
回调不能复用 nonce；transfer 失败会 FAULT 并原子回滚两次写入。经过 witness 的
`Runtime.Transaction.Sender` 同时作为已提交 submitter 与 GAS 付款账户，入口 invocation
script hash 不会被误当作 EOA。

### 2. 批次生成器读取队列

RollupHub 分配序号和期限并发出 `ForcedTransactionEnqueued` 事件。批次生成器通过
`IForcedInclusionSource.DrainForBatchAsync` 按序号读取最多 256 条待处理交易并放在批次开头。
读取到交易时，即使缓存命中，RPC 来源仍会调用 `RollupHub.getNextForcedNonce(chainId)`
核对队首。若 L1 已前进，来源会重新读取一次。若缺少更早的序号、重读后队首仍不匹配或
返回的序号不连续，批次生成会中止。此时应核对 RollupHub 地址、扫描起始高度和扫描游标。

队首已被持久化批次预留时，后续强制交易必须等待，普通批次可继续生成。
队首尚未预留却有后续交易已被预留时，即使该交易不在本次读取范围内，也会中止生成。
队列为空时跳过历史见证查询。
队列非空时，内置见证库使用不可变的[预留序号集合](persistence.md)查询，提交新批次时增量更新。

封批只预留条目。RPC 来源在 L1 确认消费后才删除对应记录。若治理撤销批次，批次生成器
会在清除[回滚检查点](persistence.md)前恢复受影响的序号和原始交易哈希。

结算流程把从见证恢复的批次承诺交给 `RpcForcedInclusionFinalizationClient`。
结算与强制交易使用同一个 RollupHub 地址时，一次只读 `invokescript` 会返回批次状态、承诺、
队首和每笔交易的 `isConsumed` 标记。客户端比对证明字节以外的承诺字段，验证每条 Merkle 路径，
并检查消费标记是否与队首一致。全部已消费时无需写入。如果补交过交易，还需再次读取快照，
确认批次未被替换且全部交易均已消费，之后才能确认本地队列和证明清单。

分开部署的合约使用逐项读取，需要支持 `getNextForcedNonce`。若旧版结算合约只提供
`getFinalizedTxRoot`，该次读取只能核对交易根，无法确认其他承诺字段。

### 3. 记录逾期

每轮 `CensorshipDetector` 从队首读取一次，最多检查 1,000 条待处理交易。
如需检查全部已知条目，可调用 `HasOverdueEntryAsync`。

任何人都能对尚未消费的条目调用 RollupHub 的 `reportCensorship(chainId, nonce)`。
期限前调用返回 false。到达期限后，首次成功调用记录事件，重复上报会触发合约错误。
条目仍在队列中，链继续运行。接口不接收排序器地址。本地 `CensorshipReport` 的归因只供参考。

### 4. 审核事件

有权限的操作方可另行调用 `GovernanceController.pauseChain(chainId)` 紧急暂停链。
治理方必须独立复核已终局的 dBFT 证据，不能仅凭委员会成员身份认定责任人。
治理锁定后，罚没抵押需要通过 `GovernanceController.slashSequencerViaProposal` 执行。

## Walk #3:多 L2 证明聚合(Phase 5)

<p align="center">
  <img src="../figures/proof-aggregation.svg" alt="多 L2 证明聚合:8 个 L2 批次经 3 轮两两的 IRoundProver.Combine 缩减为单个 AggregatedCommitment,NeoHub.SettlementManager 一次调用即可验证" width="900">
</p>

`Neo.Plugins.L2Gateway.BinaryTreeAggregator` 做 log(N) 轮的两两归约 ——
每轮在相邻兄弟上调用可替换的 `IRoundProver.Combine`。

`IRoundProver.Combine` 是可替换的热路径:

- `PassThroughRoundProver`:仅供参考的 Hash256 + 长度前缀拼接；生产链上发布会拒绝
  pass-through backend，不能把它当成有效性证明。
- `MultisigRoundProver`:Secp256r1 阈值证明轮次(生产实现,见
  `src/Neo.Plugins.L2Gateway/MultisigRoundProver.cs`)。
- `MerklePathRoundProver`:针对聚合 root 的逐成员包含证明(生产实现,同目录)。
- `Sp1RecursiveRoundProver` 固定 backend `0xC2`；终端递归证明内置于
  `bridge/neo-zkvm-gateway-guest` 与 `bridge/neo-zkvm-gateway-host`。guest 只验证
  编译期 batch VK 锁定、public values 精确等于 `0x00 || batch.PublicInputHash` 的
  SP1 compressed child，再 commit `0x00 || Hash256(binding170)`。Halo2/Risc0
  仍可作为替代 seam，但不是当前内置路径。

`AggregatedCommitment` 携带:
- 全部成员 `L2BatchCommitment`。
- L2→L2 消息根之上的 `GlobalMessageRoot`(用于 L2-to-L2 包含证明)。
- 聚合后的证明字节。
- `BackendId`,以便 L1 端验证正确路由。

发布路径不允许直接写 Router。RPC publisher 只查询 `MessageRouter` 做幂等 reconciliation，
随后把 aggregate 与严格排序的 12-byte `(chainId:uint32 LE,batchNumber:uint64 LE)` references
提交到 `SettlementManager.PublishGatewayGlobalRoot`。SettlementManager 要求每个 batch 当前仍
finalized 且已启用 Gateway，从 finalized records 重建精确 commitment/message roots，推进
每链不可回退 watermark，再在同一交易中调用 `MessageRouter.PublishGlobalRoot`。Router fault
会回滚 watermark；成功发布后，不得再回退低于已发布 watermark 的 batch。

## Walk #4:可观测性 —— 发出、快照、抓取

<p align="center">
  <img src="../figures/telemetry-pipeline.svg" alt="可观测性流水线:插件发往 IL2Metrics,快照成时间点拷贝,经 PrometheusExporter 导出,由 MetricsRequestHandler 经 MetricsHttpServer 服务,被 Prometheus 抓取" width="900">
</p>

横切的可观测层。每个做实质性工作的插件都向共享 `IL2Metrics` sink 发指标;一个 HTTP
端点服务结果。

组合根是 `Neo.Plugins.L2Metrics.L2MetricsPlugin`。运维者先构造它,再把每个 L2 插件
的 `WithMetrics()` setter 接到 `metricsPlugin.Metrics`。之后,每条 counter /
histogram / gauge 都通过单次 Prometheus 抓取可达:

- `l2.batch.sealed/seal_latency_ms/tx_count`(`L2BatchPlugin` → `BatchSealer`)
- `l2.settlement.submitted/submit_latency_ms/submit_failures` + `l2.proving.generated/latency_ms`(`L2SettlementPlugin`)
- `l2.da.published/publish_latency_ms/publish_failures`(`MetricsEmittingDAWriter`,按 mode 打标)
- `l2.bridge.deposits/withdrawals` + 拒绝变体(`Deposit/WithdrawalProcessor`)
- `l2.rpc.calls/latency_ms/failures`(`L2RpcMethods`,按 method 打标)
- `l2.gateway.aggregations/aggregation_rounds/aggregation_latency_ms/batches_aggregated`(`BinaryTreeAggregator`)
- `l2.sequencer.{registered,exits_started,exits_finalized,committee_size}`(`InMemorySequencerCommitteeProvider`)
- `l2.forced_inclusion.observed`、`l2.censorship.reports`、`l2.challenge.{fraud_proofs,bisection_rounds}`
- `l2.audit.runs/failures`(`ChainAuditor`,内建)
- `l2.messaging.emitted`(`L2Outbox`)

`MetricCatalog` 给每条指标存运维侧描述,`PrometheusExporter` 把它嵌入 `# HELP` 行,
让 exposition 自带说明。基于反射的完整性测试(`UT_MetricCatalog`)在新加
`MetricNames` 常量却没添 catalog 条目时让构建失败。组合根集成测试
(`UT_E2E_L2MetricsPlugin_CompositionRoot`)经一个 sink 驱动以上每个组件,断言每
个指标家族都出现在真实 HTTP 抓取中。

完整目录和接线样例见 [`telemetry.md`](./telemetry.md)。

## Walk #5:持久化状态 —— 默认 IL2KeyValueStore + RocksDB

Neo Elastic Network 的"L2 组件持有内存字典"模式在测试 + devnet 没问题,但生产里
不可接受:半途退出的排序器在重启时丢失 ExitsAtUnixSeconds deadline,可能把本应
冷却的排序器重新接受,或者无法完成已过窗口的退出。同样的正确性风险也存在于已
最终化的消息证明、提款证明、已消耗的强制纳入 nonce、DA 负载。

方案:显式 `IL2KeyValueStore` 抽象(`src/Neo.L2.Persistence/`),两份实现:

- `InMemoryKeyValueStore` —— 带 `LexicographicByteArrayComparer.Instance` 的
  `SortedDictionary<byte[], byte[]>`。devnet / 测试默认。
- `RocksDbKeyValueStore` —— 基于 `RocksDB` NuGet 包(v11.8.1.4423,
  命名空间 `RocksDbSharp`),Snappy 压缩。生产默认。

`IDurableL2KeyValueStore` 是 RocksDB 实现的显式重启耐久能力。
`KeyValueProofWitnessStore.IsDurable` 继续传递该能力；生产 settlement 组合会拒绝未声明
耐久能力的 witness 或 forced-inclusion event store。通用 `Wire` 路径仍保留给内存测试
和自定义 devnet。

6 个 L2 组件接受 `IL2KeyValueStore` ctor 参数,带向后兼容的、把
`InMemoryKeyValueStore` 接好的默认 ctor:

| 组件 | 持久化什么 |
| --- | --- |
| `KeyedStateStore` | (asset, holder) → balance 条目 |
| `InMemoryL2RpcStore` | 提款 + 消息证明(其它内存字典可从 L1 重建) |
| `InMemoryMessageRouter` | 已最终化的消息证明 |
| `InMemoryForcedInclusionSource` | 已消费序号、队列归档和恢复的条目 |
| `InMemorySequencerCommitteeProvider` | 委员会成员 + 退出窗口(write-through 字典) |
| `PersistentDAWriter` | 内容寻址的批次负载 |

devnet 的 `--data-dir <path>` 标志在一个根目录下自动接好其中四个(state、RPC
proof、sequencer、DA)—— 运维者两个命令就看到端到端持久化故事:

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5 --data-dir /tmp/devnet1
dotnet run --project tools/Neo.L2.Devnet -- 0 --data-dir /tmp/devnet1
# 第二条命令以只读方式打开各库，核对已持久化的批次历史。
```

测试既钉死按组件的重开行为,也钉死合并故事的集成测试
(`UT_E2E_Persistence_FullStack`),让把两个 store 误塞同目录或漏装某组件的 refactor
在测试套件里炸开,而不是在 devnet 重启时炸。运维接线 + 按组件的"X 丢了会出什么事"
表见 [`persistence.md`](./persistence.md)。

## Walk #6 独立 DA 恢复

生产 ZK 宿主通过 `ZkLocalHostComposition.Open` 绑定独立的 `IProductionDAReader`。
读取器必须与写入器的模式及回执类型一致，且二者必须是独立实例。`RecoverFromDaAsync`
校验回执与内容承诺、`ExecutionPayloadV1` 的规范编码、链 ID 和批次连续性。

内置客户端通过 `ISettlementBatchSnapshotClient.GetBatchSnapshotAsync` 读取同一批次的状态与承诺。
RPC 客户端使用一次只读调用，内存客户端在同一把锁下取得两者。未知或已撤销的批次必须返回空承诺。
批次仍在链上时，先核对链 ID 和批次号，再执行恢复。

新批次先执行并持久化不可变记录，逐字节回读后才提交执行状态。重试时若记录已存在，
先核对负载与回执，避免重复执行或覆盖。L1 已记录批次时，恢复会比对除证明字节外的全部
承诺字段，包括证明类型。证明清单缺失时优先采用 L1 记录的证明，没有证明字节时调用证明服务。
清单已存在时保留证明和交易 ID。回读清单并确认终局后，才发布结果并确认工件可清理。
此操作恢复单个批次，不自动重建整条链的历史。

## Walk #7 从 L2 到 L1 的消息终局

L1 确认终局后，`CanonicalSettlementPipeline` 从同一不可变记录的 `NEO4EFX1` 执行效果恢复消息，
核验交易、收据、Gas、提款及两类出站消息根，再用 `FinalizedMessageProofGenerator` 生成包含证明。
`IFinalizedMessageProofSink` 将证明交给消息路由器和 RPC 持久化存储。相同内容可以重复发布，
冲突记录不得覆盖。Pending 或 Challengeable 阶段不发布证明。

发布和回滚消息或提款证明时，系统使用 `ValidateAndEncode` 返回的叶哈希和规范字节，
校验后不再读取调用方的证明缓冲区。`RecordFinalized`、`RecordFinalizedProof`、
`RecordMessageProof` 和 `RecordWithdrawalProof` 仅供导入可信字节。
这些方法缺少原始记录和根，无法验证包含关系。同一存储内，同类证明的同一键可重复导入
相同字节，内容冲突会抛出 `InvalidDataException`。治理回滚撤销匹配的旧证明后才可写入新证明。

本地消息的哈希、编码和解码都只接受已定义的消息类型，载荷上限为 1 MiB。
`MessageBuilder` 在计算哈希前复制收发地址和载荷。消息树保存独立快照，
每份证明持有独立的哈希副本，修改返回的证明不会影响批次记录或同批的其他证明。

两种路由器都通过 `L2Outbox.AddRange` 在本地整批暂存消息。目标链 0 进入 L1 消息树，
其他目标链（包括链 1）进入 L2 消息树。来源 L2 由配置或首次成功写入确定。
消息必须跨链，收发地址和序号必须非零，哈希必须与规范编码一致。同一发件箱中，
哈希重复或同一发送方向同一目标链重复使用序号，都会导致整批拒绝。
原生执行还会跨目标链检查同一发送方的序号。

校验失败或提交前检测到取消时，两棵树和已发消息计数均保持不变。
通过 `GetSnapshot()` 可同时读取两棵树的根和计数。发件箱公开的树仅供查询和生成证明。
本地暂存不代表批次已终局或消息已送达。事件可以有包含证明，但 L1 接收入口只处理调用。

`SharedBridge.FinalizeL2ToL1Message` 解析规范的 61 字节消息头，核验来源链、目标链、消息类型和负载长度。
合约使用 `RollupHub.VerifyL2ToL1MessageWithProof` 对指定终局批次的消息根验证包含证明。
接收方调用前记录消息哈希，调用失败时由 NeoVM 事务回滚标记与接收方状态。本地证明供应不包含签名、出资或目标链投递。

## Walk #8 不变量审计 —— `ChainAuditor` + 6 项检查

结算给规范批次;证明用密码学绑定状态转移;DA 让负载可恢复。但这些都不直接回答运维
者第二天的问题:*"链是否仍然 well-formed?"* 这就是 `Neo.L2.Audit.ChainAuditor` 的
位置 —— 它把一序列 `IAuditCheck` 不变量组合起来,在 ops 侧周期性 schedule 上跑批次
序列。失败 bump `l2.audit.failures` 给面板;报告按 check + batch 命名每个失败发现。

内建检查(devnet 接线全部 6 项):

| 检查 | 抓什么 |
| --- | --- |
| `ContinuityCheck` | 跨批次状态根连续性 + 单调批次号 + 不重叠的块区间 |
| `NoZeroProofCheck` | "soft-sealed 但从未证明"的批次 —— `ProofType.None` 或空证明字节 |
| `ProofValidityCheck` | 密码学验证器拒绝该证明对应的 public inputs |
| `PublicInputHashConsistencyCheck` | 已存的 `PublicInputHash` 与承诺字段哈希结果不匹配(篡改提交) |
| `BatchRangeCheck` | 批内不变量:`firstBlock <= lastBlock`、`batchNumber >= 1` |
| `DAAvailabilityCheck` | DA 层把证明承诺所绑定的负载丢了 |

每条检查成功时返回一条 summary `AuditFinding`,失败时按失败一条;auditor 捕获坏
的自定义 check(`RunAsync` 抛 `Exception`)并把它们转为失败发现,这样一个坏 check
不会中止整次 pass。混合 chainId 的批次列表在按 check 流水线上游被
`ArgumentException` 拒绝。

集成测试 `UT_E2E_AuditPipeline` 在真实 attestation 签名链上端到端演练 3 个场景:
健康(全 6 项过 + 指标计数)、`BatchRange` 违规(被正确细节抓住 + 计数器递增)、
DA-dropped(被 `DAAvailabilityCheck` 针对从未看到负载的 writer 专门抓到)。

## `doc.md` 各节在代码中的位置

- **§3.2 NeoHub（支柱 1: RollupHub）** —— 核心汇总枢纽，合并 L2 准入注册、批次结算（提供原子单步 `submitAndFinalizeBatch`）、DA 记录、强制入列队列与 Merkle 提款证明验证。`contracts/NeoHub.RollupHub/` + `Neo.L2.Settlement.Rpc`。
- **§3.2 NeoHub（支柱 2: SharedBridge）** —— 统一资产金库与跨链消息路由。`contracts/NeoHub.SharedBridge/` + `Neo.L2.Bridge.*` + `Neo.L2.Messaging.*`。
- **§3.2 NeoHub（支柱 3: ZkVerifier）** —— 统一有效性证明器，整合 ZK 证明路由、VK 注册表与 SP1 6.2.x BN254 Groth16 配对密码学计算。`contracts/NeoHub.ZkVerifier/` + `Neo.L2.Proving.RiscVZk`。
- **§3.2 NeoHub（支柱 4: GovernanceController）** —— 统一治理与风控，整合理事会多签、时间锁、双层紧急暂停（`pauseChain`/`freezeAll`）与定序器质押罚没。`contracts/NeoHub.GovernanceController/` + `Neo.L2.Sequencer`。
- **§4 Neo Gateway** —— 证明聚合。`Neo.Plugins.L2Gateway` 加 `bridge/neo-zkvm-gateway-{guest,host}` SP1 递归终端证明。
- **§5 L2 链内部** —— 按 L2 的插件布局。`Neo.Plugins.L2Batch / L2Settlement / L2Bridge / L2DA / L2Prover / L2Rpc`。
- **§7.1 Sequencer / dBFT** —— 委员会选择。`contracts/NeoHub.SequencerRegistry/` + `Neo.L2.Sequencer`。
- **§7.2 Batcher** —— 块 ↦ 批次。`Neo.L2.Batch.BatchBuilder` + `Neo.Plugins.L2Batch.L2BatchPlugin`。
- **§7.3 StateRootGenerator** —— 按批次的根。`Neo.L2.State.*` + `Neo.L2.Executor.State.KeyedStateStore`；生产 SP1 capture/原子 transition 在 `Sp1StateWitnessSource`。
- **§7.4 DAWriter** —— DA 层抽象。`Neo.L2.Abstractions.IDAWriter` + `Neo.Plugins.L2DA.*`。
- **§7.5 ProverAdapter** —— 3 阶段证明。`Neo.L2.Proving.Attestation / Optimistic / RiscVZk`、`Sp1SettlementExecutionStack`、host-native `neo-zkvm-executor` + `bridge/neo-zkvm-host/`(进程外 Stage-2)。
- **§8 证明系统** —— 证明规格。`src/Neo.L2.Executor/SPEC.md`。
- **§9 代币 / GAS 模型** —— 桥接资产记账。`Neo.L2.Bridge.AssetRegistry` + Neo Core 原生 `L2BridgeContract`。
- **§10 Neo Connect** —— 跨链消息传递。`Neo.L2.Messaging.*` + Neo Core 原生 `L2MessageContract`。
- **§11 桥** —— SharedBridge 设计。`contracts/NeoHub.SharedBridge/` + `Neo.L2.Bridge.*`。
- **§12 数据可用性** —— DA 分级。`Neo.L2.DAMode` + `Neo.Plugins.L2DA.*`(含 `NeoFsLikeDAWriter`)。
- **§13 L2 原生合约** —— L2 上系统合约。`external/neo/src/Neo/SmartContract/Native/L2NativeContracts.cs`(10 个合约)。
- **§14.1 L2 RPC** —— RPC 方法面。`Neo.Plugins.L2Rpc.L2RpcMethods`(10 个方法,含 `getsecuritylabel`)。
- **§14.2 neo-stack CLI** —— 启动框架。`tools/Neo.Stack.Cli/`。
- **§15.1 Tx 流** —— 热路径。本文档 Walk #1。
- **§15.2 充值** —— L1→L2。`Neo.L2.Bridge.DepositProcessor` + Neo Core 原生 `L2BridgeContract.ApplyDeposit`。
- **§15.3 提款** —— L2→L1。`Neo.L2.Bridge.WithdrawalProcessor` + `NeoHub.SharedBridge.FinalizeWithdrawal`。
- **§15.4 强制纳入** —— 抗审查。`contracts/NeoHub.RollupHub/RollupHubContract.ForcedInclusion.cs` + `Neo.L2.ForcedInclusion` + `Neo.L2.Censorship`。
- **§15.5 紧急退出** —— 逃生通道。`contracts/NeoHub.EmergencyManager/`。
- **§16 治理** —— 三层治理。`contracts/NeoHub.GovernanceController/`(委员会、timelock、准入策略)。
- **§17 威胁模型** —— 缓解措施。分布在整个代码库;质押 + 罚没在 `SequencerBond`。
- **§18 分阶段铺开** —— Phase 0–6 计划。`IMPLEMENTATION_STATUS.md`(按阶段状态矩阵)。
- **§19 模块布局** —— 推荐结构。本仓的 `src/`、`contracts/`、`tools/` 布局。
- **§20 MVP** —— Phase-0 成功标准。`tests/Neo.L2.IntegrationTests/UT_Mvp_Phase0_Sidechain`。
- **§22 设计权衡** —— 已做的选择。本文 + `ARCHITECTURE.md`。
- **横切** —— 可观测性。`Neo.L2.Telemetry` + `Neo.Plugins.L2Metrics`;运维目录见 [`telemetry.md`](./telemetry.md)。
