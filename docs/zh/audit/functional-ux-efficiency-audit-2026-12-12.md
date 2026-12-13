# Neo N4 Elastic Chain 功能、架构、效率与 UX 综合审计报告（2026-12-12）

[English summary](../../audit/functional-ux-efficiency-audit-2026-12-12.md)

## 1. 审计范围与核心约束

本轮审计覆盖 Neo N4 Elastic Chain 的 5 个核心维度，全程严格遵守以下不变量：
- **不修改固定 SP1 prover crate**：`bridge/neo-execution-core/`、`bridge/neo-zkvm-guest/`、`bridge/neo-zkvm-gateway-guest/`、`external/neo-vm-rs/` 保持零改动。
- **不修改外部 Solidity 路由器**：`external/foreign-contracts/eth/*.sol` 保持零改动。
- **不破坏规范线格式与 ABI**：`BatchSerializer`、`MessageHasher`、`MerkleProofSerializer`、`L2ChainConfigSerializer` 与 `NEO4*` 二进制魔数完全兼容。

---

## 2. 协议与合约正确性修复（Phase 1）

1. **`NeoHub.RollupHub` 紧急退出边界与全局 Epoch 单调性**
   - `VerifyEmergencyWithdrawalLeafWithProof` 在 `!IsGatewayEnabled(chainId)` 时改为读取 `GetLatestFinalizedBatchNumber`，使未启用 Gateway 的链亦可验证本地最终化紧急提款。
   - `PublishGatewayGlobalRoot` 新增严格正整数单调递增 `batchEpoch`（持久化于 `PrefixLatestGlobalEpoch = 0x0E`）并新增 `[Safe] GetLatestGlobalEpoch()` 视图方法，重编 `NeoHub.{RollupHub,SharedBridge}` 工件并通过全部 409 项 VM 合约测试。
2. **`NeoHub.SharedBridge` 入站域校验**
   - `Deposit` 与 `SendMessage` 增加 `AssertTargetChainActive(targetChainId)` 校验，阻止向未注册或未激活目标链写入托管与跨链消息。
3. **`Neo.Hub.Deploy` 治理锁定前多签注册顺序**
   - `LiveDeployCommand.PostDeploy` 在锁定 `ZkVerifier` 注册表前先将 `MultisigVerifier` 注册至 `GovernanceController`。
4. **`L2BatchPlugin` 流水线化强制纳入交易拉取**
   - `DrainUnreservedForcedTransactions` 在队列头 nonce 正等待 L1 最终化时返回空切片而非阻塞后续普通 L2 批次打包，同时对非队头 FIFO 缺口保持 fail-closed，并校验非空输入。
5. **`CanonicalNativeExecutionAdapter` V1 ZK 语义对齐说明**
   - 复核确认固定 crate `bridge/neo-execution-core/src/native.rs:526` 中的 `validate_bridged_token` 要求 `token.owner == bridged_nep17_hash()`。C# 侧 `CanonicalNativeExecutionAdapter` 与固定 Rust guest ELF 保持严格 1:1 语义一致，确保无需重编或变更 ELF VKey 即可通过 SP1 证明校验。
6. **`InMemoryL2RpcStore` ExitModel 解析、`RpcSequencerCommitteeProvider` 默认 ABI 与 `L2SettlementStoreLayout` 持久化**
   - `OpenFromChainDirectory` 允许 `ExitModel.Delayed` 与 `permissionlessExit: true` 组合并精准拦截矛盾配置；`RpcSequencerCommitteeProvider` 默认采用 `GovernanceController` 语义 ABI；`L2SettlementStoreLayout` 为 `MessageRouterFinalizedProofs` 启用 RocksDB 持久后端并在 Multisig/Optimistic/Production 组合根中接入 `IFinalizedBatchSink`。

---

## 3. 运行时、持久化、证明器与 Watcher 性能优化（Phase 2）

- **流式/迭代式 Settlement 回滚**：`CanonicalSettlementPipeline.Rollback.cs` 消除 `List<ProofWitnessArtifactV1>` 全量内存缓冲，改为流式枚举与迭代 `while (true)` 状态刷新循环。
- **`RocksDbKeyValueStore` 差量 CompareExchange & 零冗余拷贝**：`CompareExchangeAll` 仅写入实际变化的键并跳过空 WAL 提交；迭代器移除重复 `.Clone()`。
- **执行与 Merkle 热路径降分配**：`Sp1StatefulBatchExecutor` / `Sp1StateWitnessSource` 切换至 O(1) `CaptureCurrentRoot()` 并移除临时暂存文件的 `WriteThrough` 标志；`KeyedStateMerkleTree.ComputeRoot`、`KeyedStateStore` 与 `MessageHasher` 增加 `ReadOnlyMemory<byte>` 与栈分配路径；`PooledBatchSerializer` 消除双重缓冲区复制。
- **Gateway & L2Rpc 数据结构与并发度升级**：`BinaryTreeAggregator._pending` 升级为 `Dictionary<(uint, ulong), L2BatchCommitment>`；`GatewayOutbox.Enqueue` 在字节相等时跳过重复编解码；`InMemoryL2RpcStore` 热点读写锁升级为 `ReaderWriterLockSlim`；`JsonRpcClient` + `L1BlockEventScannerCore` 改用 `SocketsHttpHandler` 与有序 4 路并发拉取 `getapplicationlog`。
- **Rust Prover & EVM Watcher 优化**：`neo-zkvm-host` 缓存 `CpuProver`；`neo-zkvm-gateway-host` 将 `MAX_VERIFIED_COMPLETED_CACHE` 提升至 `65536`；`neo-bridge-watcher-eth` 预计算路由器/Topic hex 并缓存安全高度 `effective_head`。

---

## 4. CLI 易用性与脚手架修复（Phase 3）

- 统一 `Neo.Stack.Cli`、`Neo.Hub.Deploy`、`Neo.L2.Bridge.Cli` 与 `Neo.L2.Faucet.Cli` 对 `--flag=value` 语法、未知参数非零退出码及子命令 `--help` 的处理。
- 修复 `neo-stack new-l2` / `scaffold-executor` 的相对 `<ProjectReference>` 路径、3 参数 `ExecuteAsync` 测试签名以及 `--da` 模板默认继承，并用真实临时工程验证构建与测试通过。
- 修复 `Neo.L2.Explore audit` 在 1-based 链上误报 batch 0 断档问题、`Neo.L2.Faucet.Cli status` 按链/资产索引查询、`Neo.L2.Devnet` 对 `--config` 与 `--data-dir` 的一致性尊重，以及 `scripts/{deploy,test}-official-elastic-chains.sh` 的字段与创世根检查逻辑。

---

## 5. L2 RPC 与四语言 SDK 增强（Phase 4）

- 新增 `getlatestbatchnumber` RPC 方法（`IL2RpcStore` / `InMemoryL2RpcStore` / `L2RpcMethods` / `L2RpcServerAdapter`）并在 `EncodeBatch` 中补充只读展示字段 `proofTypeName`。
- 升级 `Neo.L2.Explore` 头部发现逻辑，优先调用 `getlatestbatchnumber` 并在面对未实现该方法的旧节点（`-32601`）时自动回退二分探测。
- 在 **C# (`Neo.L2.Sdk`)、TypeScript (`@neo-n4/sdk`)、Python (`neo-n4-sdk`) 与 Rust (`neo-n4-sdk`)** 四个 SDK 中统一补齐：
  - `getLatestBatchNumber` / `get_latest_batch_number`
  - `waitForBatchFinality` / `wait_for_batch_finality`（支持超时、轮询间隔、终止/Revert 保护及取消控制）
  - 自定义请求头透传（C# `defaultHeaders` + `SocketsHttpHandler`、TS `headers` + `AbortSignal`、Python `headers`、Rust `Clone` + `endpoint()` + `with_timeout()`）。
- 修复 `Neo.L2.Sdk.Responses.L2BatchView` 结构相等性与哈希实现，补充四语言测试覆盖。

---

## 6. 插件 Schema 与文档一致性修复（Phase 5）

- 修正 `L2Settlement`、`L2DA`、`L2Metrics` 与 `L2Batch` 的 `config.schema.json`（匹配 `ExpectedNetwork` 整型、`DAMode.Local = 255`、动态端口 `Port >= 0`、IPv6 绑定与全量配置字段），并新增 `UT_PluginConfigSchemaConformance` 自动化校验测试。
- 补全 `docs/SUMMARY.md` 与 `docs/zh/SUMMARY.md` 长期缺失的 [`docs/zh/specification/14-external-bridge.md`](../specification/14-external-bridge.md)。
- 更新操作指南与样本 README 中指向 Lean NeoHub 4-Pillar 架构（`NeoHub.RollupHub`、`NeoHub.SharedBridge`、`NeoHub.ZkVerifier`、`NeoHub.GovernanceController`）的命令、合约名称与 RocksDB 全持久化说明。
