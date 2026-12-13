# 结算方法面对应性模型 — 2026-09-18

doc.md §3.2 结算方法面与已部署 RollupHub 合约 manifest（解析自重新生成的
TestingArtifacts——与 VmTests 执行所用的 NEF/manifest 相同）之间的
spec-to-implementation 对应性模型。这是手写抽象，**不是** C#/NeoVM 验证器。

## 本模型曾捕获并现已钉住的出入

运行本检查暴露了真实的 doc↔code 出入：doc.md §3.2 声明了
`revertBatch(chainId, batchNumber)` 与 `lockGovernance()`，但合约两者皆未实现。两者现已
实现（见 CHANGELOG），模型钉住已关闭的方法面：

- **每个 doc 声明的结算方法都以声明的参数数存在**：历史 `submitBatch(4)` 和
  `submitAndFinalizeBatch(4)`，当前 `submitBatchV2(4)` 和 `submitAndFinalizeBatchV2(4)`，
  `finalizeBatch(2)`、`revertBatch(2)`、`publishGatewayGlobalRoot`（长尾，仅查存在性）、
  `setGovernanceController(1)`、`lockGovernance(0)`、`isGovernanceLocked(0)`、
  `getCanonicalStateRoot(1)`、`isProofTypeCompatible(2)`。V1 拒绝非零 forced count；
  V2 将 count 和由 L1 storage 独立导出的 queue binding 封入 384 字节 public-inputs 域
  （见 batch-spec 模型）。
- revert/lock 不变量：`revertBatch` 取 (chainId, batchNumber)；`lockGovernance` 无参；
  `isGovernanceLocked` 可查询。
- 注册接口应提供 `registerChain(chainId, configBytes, genesisStateRoot)`、
  `updateChain(chainId, configBytes)`、`pauseChain(chainId)` 和 `resumeChain(chainId)`。
  保留单参数 `updateChain(configBytes)` 供已有调用方使用。模型校验参数类型和顺序、返回类型，
  拒绝同名同参数数量的重复入口。三项注册查询 `isActive`、`getChainConfig` 和
  `getGenesisStateRoot` 均须标记为只读。

模型检查 23 项义务。`settlement-abi-result.json` 记录结果、规范和脚本哈希及信任假设。
检查方法前会核对独立 NEF 与类型化测试文件中内嵌的字节码是否完全一致。
八项自测覆盖字节码不符、当前清单、缺少方法、重载顺序变化与缺失、参数顺序错误、签名重复、
查询未标为只读和清单缺失。

## 边界与限制

本模型覆盖**方法面对应性**——doc 声明的结算 ABI 已按声明参数数实现。它不建模方法体的
执行语义、GovernanceController 中继提案机制、签名/witness 验证或桥接 ABI（独立义务）。
锁后授权依赖对 GovernanceController 合约的 `Runtime.CheckWitness`；中继路径的执行语义
在 GovernanceController 中。

## 复现

```sh
.venv-formal/bin/python -m unittest discover -s scripts/formal -p 'test_*.py' -v
.venv-formal/bin/python scripts/formal/verify_settlement_abi.py
```

Windows 使用 `.venv-formal/Scripts/python`。