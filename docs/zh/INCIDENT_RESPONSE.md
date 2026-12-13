# Neo N4 事件响应手册

> **版本：** 2.0  
> **最后更新：** 2026-09-06  
> **密级：** 运维（仅限内部）  
> **复审周期：** 每季度，或任一事件结束后

---

## 目录

1. [紧急联系人](#1-紧急联系人)
2. [事件分级](#2-事件分级)
3. [紧急暂停激活](#3-紧急暂停激活)
4. [状态根重建](#4-状态根重建)
5. [DA 层损坏恢复](#5-da-层损坏恢复)
6. [SP1 证明器状态机失步](#6-sp1-证明器状态机失步)
7. [排序器委员会双签](#7-排序器委员会双签)
8. [跨链桥利用遏制](#8-跨链桥利用遏制)
9. [沟通模板](#9-沟通模板)

---

## 1. 紧急联系人

### 主升级路径

| 角色 | 联系方式 | 渠道 | 可用性 |
|------|---------|------|--------|
| 安全负责人 | security@neo-n4.io | 邮件 + PGP | 7×24 值班 |
| 核心开发 | dev@r3e.network | Discord + GitHub | 工作时间（UTC 9–18） |
| 治理委员会 | council@neo-n4.io | 多签提案 | 预约会议 |
| 外部审计 | audit-firm@security.com | 安全通道 | 按需 |

### 检测基础设施

| 系统 | 端点 | 用途 |
|------|------|------|
| 指标 HTTP | 节点 metrics 端口 `GET /metrics`（默认 9090） | Prometheus 全量 `l2.*` 指标 |
| 存活探针 | `GET /healthz` | 存活检查 |
| 就绪探针 | `GET /readyz` | settlement 过期时返回 503 |
| 运维状态 | `GET /operatorstatus` | 完整 JSON 状态文档 |

完整指标目录见 [docs/telemetry.md](../telemetry.md)。

---

## 2. 事件分级

### SEVERE（P0）— 必须立即处理

**定义：** 正在发生、造成即时资金损失、共识失败或网络分裂的威胁。

**示例：**
- 智能合约漏洞导致资金持续被抽走
- 排序器委员会成员双签
- DA 层损坏影响批次最终性
- 需要紧急暂停以中止恶意行为

**检测信号：** `l2.settlement.poisoned` = 1、`l2.da.is_available_results` = 0、`l2.challenge.fraud_proofs` 持续上升。

**响应时间：** <15 分钟  
**必做动作：** 立即遏制，1 小时内公开披露

### HIGH（P1）— 紧急响应

**定义：** 影响重大但尚未被利用的漏洞。

**响应时间：** <4 小时；24 小时内给出修复计划。

### MEDIUM（P2）/ LOW（P3）

按变更窗口处理；记录根因与后续加固项。

---

## 3. 紧急暂停激活

1. **确认威胁**：对照 P0 定义；保留证据（tx hash、日志、指标快照）。
2. **激活暂停**：通过 `GovernanceController` 的紧急暂停路径（或已授权的 emergency key），使目标链/合约进入 paused 状态。`RollupHub` 的最终化在链暂停时必须 fail-closed。
3. **验证效果**：
   - `FinalizeBatch` / 新结算调用被拒绝；
   - `/readyz` 反映不可用；
   - 仅紧急出口（若配置）仍可用。
4. **通报**：使用 §9 模板；通知治理委员会与安全值班。
5. **恢复门槛**：根因定位 + 修复验证 + 治理批准后，按同一治理路径解除暂停。

---

## 4. 状态根重建

适用：本地状态损坏、节点丢失 RocksDB、或需要对照链上最终化根。

1. 停止 batcher/sequencer 写入。
2. 从已最终化批次的 DA / 证明工件重建 `NEO4STW1` 完整状态见证。
3. 使用同一执行语义（`Sp1StatefulNeoVmV1` 或已注册配置档）重放批次，核对 `preStateRoot → postStateRoot` 与链上 `RollupHub` 记录一致。
4. 仅在字节级一致后恢复写入路径；不一致时升级为 P0 并禁止自动恢复。

先停机并保留原始数据的离线副本。若源库仍可读取，还可以创建 checkpoint。
将 `$StateArchive` 和 `$StateSha256` 设为已核实的归档路径与独立保存的摘要。

```powershell
neo-stack rocksdb-backup --database-dir /var/lib/neo-l2/data/state --backup-dir /mnt/backups/pre-recovery/state --retention-days 7
neo-stack rocksdb-restore --snapshot-file $StateArchive --expected-sha256 $StateSha256 --database-dir /var/lib/neo-l2/data/state
```

每次只恢复一个库。恢复后先确认各库的批次一致，并核对链 ID、证明工件和状态根。
若需回滚，保持停机，另存替换库后把输出的 `state.pre-restore-backup-<timestamp>-<id>`
目录移回 `/var/lib/neo-l2/data/state`。该目录不能传给 `--snapshot-file`。

若所有快照均不可用，请在单独目录放入核实过的 `chain.config.json`，使用原链 ID 重建创世状态。

```powershell
neo-stack validate /srv/recovery/chain.config.json
neo-stack init-l2 --chain-id $ChainId --output /srv/recovery
neo-stack bootstrap-genesis --chain-id $ChainId --output /srv/recovery
```

创世根与链上登记值不一致时必须停止，核查链身份、执行配置和源数据，禁止改用重新注册来消除差异。
创世初始化仅恢复创世状态。逐批重放需使用运维方的重放工具、已核实的批次数据和原执行配置。
核对完成后，用实际链目录与程序路径分别执行各服务的 `--dry-run`，确认就绪后再逐个启动并监测最终化状态。

---

## 5. DA 层损坏恢复

若使用本地 `PersistentDAWriter`，停机后可按实际配置恢复 DA 库。公共 DA 仍需单独向对应的服务核验。

```powershell
neo-stack rocksdb-restore --snapshot-file $DaArchive --expected-sha256 $DaSha256 --database-dir /var/lib/neo-l2/data/settlement/da
```

1. 确认损坏范围：对象丢失、校验失败、或检索超时。
2. 若启用独立 reader（`IProductionDAReader`），以 reader 为准判断是否真不可用。
3. 对已最终化批次：DA 承诺已在 L1；优先从副本/其他区域/备份恢复 payload。
4. 对未最终化批次：停止 seal，避免在不可恢复 DA 上继续结算。
5. 记录每个丢弃的生产保证与异常原因（运维日志必须可区分“真丢失”与“探测失败”）。

---

## 6. SP1 证明器状态机失步

先定位失败阶段，保留见证库和回滚记录。

- 批处理器启动时调用 `RestoreBatcherAsync`，显式本地恢复可用 `GetLatestDurableCheckpointAsync`。
  两者均无需连接 L1。若有未完成的回滚，
  核对保留见证、隔离归档、执行配置、消息源与强制交易队列。保留回滚标记和后继清单。
  若其他进程正在写入见证库，等写入结束后再重试。
- 在线 `GetLatestCheckpointAsync` 校验 L1 已记录的承诺、连续终局前缀和规范状态根。
  已在 L1 出现的批次必须有本地证明清单。尚未上链的批次可继续生成和提交证明。
  先检查 RPC 可用性及链配置。

若本地数据确需恢复，先停止所有读写进程，并选择与执行状态和证明文件相同恢复点的归档及摘要。

```powershell
neo-stack rocksdb-restore --snapshot-file $WitnessArchive --expected-sha256 $WitnessSha256 --database-dir /var/lib/neo-l2/data/settlement/proof-witness
```

用原链目录和证明器程序重新启动。若部署自定义了 `--watch` 和 `--archive`，同时传入原目录。
证明器守护进程处理排队的证明请求，结算服务负责与 L1 对账。恢复流量前检查两个进程。

```powershell
neo-stack start-prover --chain-id $ChainId --path $ChainDirectory --prover $ProverExecutable
```

1. 核对证明工件 `contentHash`、`publicInputHash`、VK id 与队列 manifest 是否一致。
2. 确认 settlement 仅在字节级校验通过且幂等可重放后推进。
3. 若证明已生成但结算未确认：使用 durable acknowledgement / 重启恢复路径，禁止 TTL 删除工件。
4. 若 VK/ELF 轮换：重新固定 gateway batch VK WORDS，并走发布流程。

---

## 7. 排序器委员会双签

1. 收集双签证据（两条冲突签名消息、相同高度/轮次）。
2. 通过质押/欺诈证明路径提交证据；按协议 slash。
3. 暂停受影响链的最终化，直至新的验证者集完成治理轮换。
4. 保留证据供审计与对外披露。

---

## 8. 跨链桥利用遏制

1. 立即暂停相关资产入金/出金（SharedBridge / ExternalBridge 治理紧急路径）。
2. 冻结未消费的 payout 队列；核对 nonce 与已签名消息。
3. 通知对侧链 watcher 停止推进 cursor（cursor 在 submit 失败时不得前进）。
4. 资金追回与披露按治理与法律流程执行。

---

## 9. 沟通模板要点

- **事实**：发生了什么、影响范围、已确认/未确认信息。
- **遏制**：已采取的暂停/隔离动作。
- **用户**：资金是否安全、需要用户做什么（通常：无需操作）。
- **后续**：时间线、下一次更新时间、安全联系渠道。

不要在未完成根因分析前给出最终定性；不要公开未脱敏的密钥、内部主机或未修复细节。
