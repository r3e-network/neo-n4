# 中文版本：Neo N4 发布就绪缺口清单

> 对应原始报告：[docs/audit/release-readiness-gaps-2026-11-16.md](../../audit/release-readiness-gaps-2026-11-16.md)
> 原始报告本身即为中文；本文件完整同步其内容与结论。原始报告发生变更时，本文件必须同步更新。
> 本清单记录从 2026-11-16 开始、延续至 2026-11-17 的工作区时点证据，不代表后续修订已经完成独立审计或生产验收。

- 日期：2026-11-16
- 基线：`master` @ `b5e3936a81993ae6b2a81f84dc286f3b293557d4` + 未提交 B-3 工作区修改
- 范围：系统设计、架构规范与真实实现审计；RocksDB、强制包含、RPC ABI、真实 RPC、交易解析、原生执行器、Gateway outbox 的修复及本地验收；2026-11-17 继续完成 B-2 费用、大交易存储和解析边界，B-3 SharedBridge canonical message ABI、入站 reserve／confirm／release 与重启 durable-artifact 恢复的代码修复和本地复验
- 发布流程权威清单：[`release-readiness-checklist.md`](../../release-readiness-checklist.md)
- 当前阶段状态权威来源：[`IMPLEMENTATION_STATUS.md`](../../../IMPLEMENTATION_STATUS.md)

本清单是当前工作区的时点证据，不是独立安全审计报告，也不是主网发布批准。

## 1. 结论与判定口径

**当前不能判定为主网就绪。** B-1 的 384-byte V2 队列身份绑定已完成本地代码／协议修复和列明验证，但未部署，也未在冻结候选 commit 上通过正式 CI 或独立审计。B-1 最终完整 .NET 解决方案实测 **2991 通过、0 失败、3 项条件跳过（2994）**，3 项均为实时 SDK 验收；SP1 五包完整非 ignored Rust 回归 **136 通过、0 失败、3 ignored**。三个 ignored 项另行实际执行：终端证明与错误 public-input 拒绝 **2/2**、Gateway 递归证明 **1/1** 通过。本地结果不替代精确修订部署、四语言实时 SDK、正式 CI 发布门禁、运维演练和独立审计证据。

随后 B-2 的代码子项已在未部署工作区完成：生产正数 GAS fee 设置／读回、GAS 回调、交易解析上限和大 entry 续块存储。B-3 的 SharedBridge `sendMessage` 已保存带 61-byte canonical header 的完整消息，payload 上限 65474 bytes；路由仅支持当前 canonical ABI，入站 deposits／calls 已统一为 reserve → durable persist → confirm／release，并在重启接受新区块前从 committed artifacts 恢复。最新串行完整本地 .NET 回归为 **3011 通过、0 失败、4 项条件跳过（3015）**，包含 1 项未提供原生执行器路径的 opt-in 测试和 3 项实时 SDK 测试；新增进程重建回归后聚焦 Messaging 74/74、Bridge 106/106、Neo.Hub.Deploy 108/108。新增 [B-2 小规模真网人工验收清单](../../audit/b2-live-acceptance-2026-11-17.md)，但真网 fee readback、有资金收费、RPC／CLI 压力测试仍未执行；真实 SP1／Gateway 证明已取消周期排班，仅在发布负责人批准后手动 release dispatch，普通 PR／master 保留轻量 encoding gate。恢复当前线性扫描全部 durable artifacts，未做大规模启动性能验证。B-3 目的链交付、DA 独立恢复以及 G 项仍未关闭，未触发 CI 或真实证明。

`IMPLEMENTATION_STATUS.md` 当前仍把所有阶段的 `Current-revision deployment evidence` 与 `Production-ready` 标为 ❌。2026 年 7 月的历史测试网证据仅适用于其记录的修订与场景，不能自动转移到当前工作区。

以下 B 项记录已确认的代码／协议风险与生产边界；G 项是发布证据缺口，不表示存在同等级的代码漏洞。

## 2. 本次验收基线

| 项目 | 当前记录 |
| --- | --- |
| 主仓库 | `b5e3936a81993ae6b2a81f84dc286f3b293557d4`，另有未提交 B-3 修改 |
| `external/neo` | `0a362a2bc7f3375c8f944c8bc4cf2d19edfff2d5` |
| `external/neo-riscv-vm` | `6d3420cf650469728f54a2627f4df93156ca5051` |
| `external/neo-vm-rs` | `afc2de3401d437613b881f3482d052e59ebfb2ec`；存在本轮之前已有的内容修改 |
| 原生执行器 | Windows release 构建；测试使用当前工作区源码，不是已批准的发布工件 |
| 节点范围 | 进程内 `NeoSystem`、官方 Kestrel `RpcServer`、真实 NeoVM、内存链 |
| 未覆盖节点范围 | 完整 Neo.CLI、钱包签名、dBFT 共识、有资金交易、公网或生产节点 |

本轮原生测试二进制 SHA-256 如下。它们只标识本次实际执行的文件，不构成发布 pin 的批准：

| 工件 | SHA-256 |
| --- | --- |
| `target/release/neo-zkvm-executor.exe` | `cfcdf502b495f8707e7ff66c89db5c8de5a05fe51a70ca422c85a54737321db0` |
| `external/neo-riscv-vm/target/release/neo_riscv_host.dll` | `490d1561fe62ea865bf35d199f1059e07c9faa2df344447b06564f32b7dcf486` |

## 3. 已取得的本地证据

- [x] **RocksDB 原生 checkpoint 与安全恢复。** 备份拒绝缺少 `CURRENT`／`MANIFEST-*` 的源目录，避免把新空库误报为有效备份；备份校验精确 checkpoint，恢复验证解包数据库、保留无关节点文件，并在安装或最终校验失败时回滚。`Neo.L2.Persistence.UnitTests` **80/80**、`Neo.Stack.Cli.UnitTests` **217/217** 通过。运维限制见 [`persistence.md`](../../persistence.md)。
- [x] **RPC canonical ABI fail closed。** 生产路由只调用 SharedBridge `getL1ToL2Message`；缺失方法、VM FAULT 和畸形响应直接失败，不回退到 `getL1ToL2`／`isConsumed` 或 raw payload。当前 `Neo.L2.Messaging.UnitTests` **73/73** 通过；用例覆盖 reserve／confirm／release、幂等确认、禁止消费后重新注册及 source／target／type／nonce 身份绑定。
- [x] **真实 RPC canonical-only 验收。** 真实 SharedBridge NEF/manifest 先执行生产 `sendMessage`，再经官方 Kestrel RPC 和生产 `RpcMessageRouter` 校验 sender、receiver、完整 canonical bytes 与 message hash；最小 NeoVM 探针覆盖规范缺方法和 VM 故障，且探针提供可返回合法消息的旧方法以证明没有回退。聚焦 **3/3** 通过；它不是钱包／dBFT／有资金部署。
- [x] **强制包含交易身份与队列一致性。** 修正 canonical tx ID、完整交易／P-256 点校验、提交者 witness、nonce 0 RPC、回滚标记与手工 Consume 顺序。真实 VM **381/381**，Neo 核心共享向量 **3/3**，Rust 共享向量 **2/2**；9 个共享向量覆盖合法重复 scope 项、真实非法曲线点、嵌套深度、截断和主动严格的非最短 varint 差异。
- [x] **规范安全取舍已记录。** `doc.md` §15.4 现明确“任何人可记录逾期报告，只有 owner/governance 可授权暂停”，避免任意报告者造成链停摆；手工 Consume 归属到证明批次以便回滚。公开和内部交易上限统一为 Neo core 的 **102400 字节**。
- [x] **B-2 费用与资源边界代码子项。** 生产部署强制正数 fee、设置后读回；RollupHub 只接受 sender 的等额原生 GAS，费用留存在自身。实测定位并修复三个链上根因：此前缺少 `OnNEP17Payment`，102400 字节数组与 null 比较触发 65536 字节 comparable-item 限制，完整 `60 + 102400` 字节 entry 超过 65535 字节单值限制。现直接校验长度并使用续块存储；最大交易已能入队并由 `getForcedInclusion` 按原编码重建，queue binding 不变。真实 VM 覆盖收费与回滚、非 GAS／错误金额、null／空／102401 拒绝、65475／65476 字节分界及最大 102400 字节交易。最大入队实测 **86,994,584,500 datoshi**，小交易为 **106,432,690 datoshi**；不是有资金目标网络钱包成本，不保证外层 L1 调用满足其交易上限。C# 哈希／execution payload 在交易复制、数组分配或 canonical parse 前执行 102400 字节限制，RPC 在 entry 切分前执行相同限制，但不能约束底层 HTTP／JSON 已发生的接收分配；Rust 外层 wire allowance 及最终 canonical parser 不变。
- [x] **B-2 时点聚焦回归与 NEF。** `Neo.Hub.Deploy.UnitTests` **106/106**、`Neo.L2.Batch.UnitTests` **146/146**、`Neo.L2.ForcedInclusion.UnitTests` **46/46**、`NeoHub.Contracts.VmTests` **387/387** 通过。RollupHub NEF 为 **30808 bytes**，SHA-256 为 `ec5235244a559e4266c47236d7a1b3c21c152182a86d5fd985cfda5ff26d3b78`；这是工作区构建记录，不替代冻结候选的可复现发布工件。
- [x] **B-3 canonical message ABI 代码子项。** 原 `SharedBridge.sendMessage` 只保存 raw payload，sender 和 targetContract 仅在事件中，RPC 却按 61-byte canonical header 解码；旧真实 RPC 测试直接预置 canonical storage，因而假通过。现 storage 与 `MessageHasher.EncodeMessage` 对齐：L1 source 为 0、类型 `Call = 2`、多字节整数 little-endian。payload 上限 **65474 bytes**，完整值不超过 **65535 bytes**，null／超限在 nonce 分配前拒绝。RPC 共享 `MessageHasher.DecodeMessage`，核对 source／target／type／nonce；未上线系统不提供旧编码迁移或旧 ABI 回退。
- [x] **B-3 聚焦回归与当前 SharedBridge NEF。** 新增真实 VM **2/2**、ABI 阶段 Messaging **74/74**、当时真实 HTTP/RPC **6/6** 通过；完整真实 VM 项目为 **389/389**。SharedBridge NEF 为 **13305 bytes**，SHA-256 `4277d303eeaec944c855bcec05afa39c92bb3314e4ca79113839453c43f0bf9a`。这是本地工作区构建记录，不改变 321-byte commitment、384-byte V2 public inputs、queue binding、Rust guest 或 ELF／VK，也不代表目的链交付、DA 独立恢复或生产部署完成。
- [x] **B-3 入站消息消费可靠性。** 原路由在 Dequeue 时直接写入内存 consumed 集：批次持久化失败会丢消息，重启后 consumed 集丢失又可能重复入批。现 deposits 与 router calls 统一 reserve → durable persist → confirm／release，pending batch 在来源确认失败时保留供幂等重试；重启先校验并确认 committed canonical artifacts，再接受新区块。恢复拒绝非法 source／target／hash 和重复槽位，Deposit／Call nonce 独立。聚焦 Messaging **73/73**、Batch **73/73**、Settlement **173/173**、Persistence **80/80**、真实 RPC **3/3** 通过；启动恢复线性扫描全部 durable artifacts，未做大规模性能验证。
- [x] **RISC-V 原生执行路径。** 构建真实 `neo_riscv_host.dll`，原 10 项 RealNative 跳过测试全部执行通过；项目总计 **34/34**。
- [x] **RISC-V freshness 工具链兼容。** 实测发现 `polkatool 0.32.0` 输出的字符串 `target-pointer-width` 与固定 `nightly-2026-08-28` 的数值目标规格不兼容；生成脚本现做精确规范化。WSL2 重建通过，重新生成的 `guest.polkavm` 与固定 blob 一致，SHA-256 为 `c350ee017776ca87133eb91df455b0fe293e609d008aceca73f5121e42e42916`。临时副本的 CRLF→LF 处理和最初失败日志均保留；正式 CI 仍未执行。
- [x] **SP1 host-native 执行边界。** 构建真实 `neo-zkvm-executor.exe`，原跳过的 C#→Rust 进程边界测试执行通过；`Neo.L2.Executor.UnitTests` 总计 **125/125**。
- [x] **SP1／Gateway 派生工件同步。** 当前 V2 队列绑定迁移已实际重建并刷新全部 ELF／VK pin、canonical witness、验证器 NEF／C# 测试工件和正例 Groth16 向量。批次 ELF SHA-256 为 `786c5c54f4cdc4973ffe758c396c172fd1e83164869b5fc38746b0414539875e`，VK 为 `008e89f1d4ee95f6d7b7a5b35fbc872e31a96a43d6cfa6b53e0ed1da868329a8`；Gateway ELF SHA-256 为 `eccc1234940b9460cce07d81e8a0f14667ce589570c5c78852118ecc97ff1e90`，VK 为 `00e675b187495f38275f21c6849569f568e94acce8485a5d3083d275ed6dee20`。SP1 NEF（2940 bytes）SHA-256 为 `74338991466f333ed4462f3f31f4ba2fc04e891c529d34f19fb8dc29710db8b0`，RollupHub NEF（29639 bytes）为 `d3008eea576dbc1a3018ad0a821196858ada54641618bdcdaf71f07a56bc5e25`。真实 host committed-vector **1/1**、完整 SP1 合约单元测试 **11/11** 通过。
- [x] **B-1 V2 跨层修复。** 384-byte V2 在偏移 352 追加真实队列绑定；L1 从已验证 storage entry 独立重算，生产 RPC 切换到四参数 V2 方法，V1 非零 forced count 拒绝。真实 VM 覆盖恶意 prover 的错误 queue identity、nonce／txHash、V1 非零消费和原子回滚。
- [x] **终端与 Gateway 真实证明。** committed-vector **1/1**；终端真实证明和错误 public-input hash 拒绝 **2/2**，耗时 2598.49 秒；Gateway 递归 Groth16 证明及 host 验证 **1/1**，耗时 4927.21 秒。日志分别为 `test-groth16-release-vector.log`、`test-host-real-proof.log` 和 `test-gateway-real-recursive-proof.log`，均位于 `artifacts/b1-forced-queue-2026-11-17/`。这是本地 WSL2 证据，不替代 G-5 的正式 CI。
- [x] **五包完整 Rust 非 ignored 回归。** `neo-execution-core`、`neo-zkvm-guest`、`neo-zkvm-host`、`neo-zkvm-gateway-guest`、`neo-zkvm-gateway-host` 合计 **136 通过／0 失败／3 ignored**；3 个 ignored 项即上述另行实际执行的真实证明门禁。首次完整运行发现 CLI 测试仍用 V1 求期望摘要，改为 authoritative V2 encoder 后聚焦 **2/2** 及全量复跑通过；失败日志保留为 `test-rust-sp1-all-initial-failure.log`。
- [x] **Gateway outbox 写入前校验。** `SavePublication` 在写入活动检查点或变更 constituent 状态前，先检查全部已持久化 constituent 的精确 canonical bytes。缺失或冲突引用不再留下导致重启恢复失败的活动检查点；新增 2 项回归，`Neo.Plugins.L2Gateway.UnitTests` **116/116** 通过。
- [x] **文档本地化门禁。** 已补齐架构审计及 B-2 的中英文文档同步；B-2 时点专项检查 **1/1**，`Neo.Hub.Deploy.UnitTests` **106/106** 通过。B-3 的中英文规范、实现状态与缺口清单同步也纳入本轮最终门禁，不以文档存在代替内容核对。
- [x] **有限范围形式化复验。** 23 个 runner 的结果已复核，模型自测 **91/91** 通过。`formal-self-tests-rereviewed-sequential.log` 末尾附带的旧 batch-length 检查因源码锚点变化失败；更新后的 `formal-batch-length-rereviewed.log` 单独通过，因此不能把混合日志描述成一次完全成功的命令，也不能把这些有限模型当作全系统形式化证明。
- [x] **条件化完整 .NET 回归。** 提供原生库与执行器路径后，38 个可执行测试程序集合计 **2991 通过／0 失败／3 跳过（2994）**；3 个跳过均为 .NET 实时 SDK。最终日志为 `test-solution-final-after-cli-test-fix.log`，SHA-256 为 `b2c26b07aeb09fd4c4e2bfeb66493077b9d3eba7b625b2507fc2db718e796848`。
- [x] **B-2 文档与轻量形式化复验。** 当前 `Neo.Hub.Deploy.UnitTests` **106/106** 通过，包含中英文文档门禁。模型自测 **91/91** 通过；其中故意修改临时源码的负向用例会打印预期锚点失败，随后独立 `verify_batch_length.py` 实测通过。复核本轮改动未改变注册、队列指针、结算状态机与资产守恒抽象后，更新相应源码指纹，四个受影响 runner 均通过，batch-length 与 forced-inclusion 结果已刷新。这些手写有限模型不证明完整 NeoVM、费用、续块或 DoS 安全。
- [x] **B-2 时点完整本地 .NET 回归。** 38 个可执行测试程序集合计 **3002 通过／0 失败／4 跳过（3006）**，1 项为未提供原生执行器路径的 opt-in 测试，3 项为实时 SDK；日志为 `artifacts/b2-forced-dos-2026-11-17/test-solution-final.log`。该阶段未设置原生执行器环境，故不与上述 B-1 条件化结果混称；两次结果均不代表正式 CI。
- [x] **B-3 ABI 阶段完整本地 .NET 回归（历史时点）。** 当时串行运行中，38 个可执行测试程序集合计 **3009 通过／0 失败／4 跳过（3013）**，1 项为未提供原生执行器路径的 opt-in 测试，3 项为实时 SDK；日志为 `artifacts/b3-message-encoding-2026-11-17/test-solution-serial.log`。首次默认并行尝试有 1 项模拟 Gateway 文件队列等待结果超过 30 秒，隔离复验 **1/1** 通过，最终串行 Gateway **116/116** 与完整 solution 均通过；未因此修改 Gateway 生产代码，也未运行实际证明。该结果不与 B-1 条件化原生执行结果或后续可靠性修复混称，不代表正式 CI。
- [x] **B-2 人工验收与证明 CI 资源边界。** 新增[小规模真网验收清单](../../audit/b2-live-acceptance-2026-11-17.md)：仅限隔离测试网／已审阅私网，初始烟雾预算固定并发 1、最多 8 笔成功付费入列、最长 10 分钟，并要求精确候选 commit、正数 fee readback、有资金付款与余额对账、外层交易边界、负例回滚、有界 RPC／CLI 负载、重启恢复及脱敏留证。该清单不是已完成的真网证据，不关闭 B-2 或 G 项。已删除真实 SP1／Gateway 证明的周期排班，改为发布负责人批准后手动 release dispatch；普通 PR／master 保留轻量 encoding gate 并要求真实证明 skipped，不自动重试或重复昂贵运行。既有只读 SDK 排班未修改；本轮未触发任何 CI、部署、广播或真实证明。
- [x] **扫描游标与未确认来源的恢复回归。** 审计 finalized nonce 已持久化但批次尚未持久化的崩溃窗口，未发现新的生产代码缺陷：scanner 先持久化 nonce 再推进游标，router 从 `LoadTrackedNonces` 恢复，deposit source 重新扫描时已跟踪 nonce 会重新物化。新增 router 与 deposit 两项进程重建回归，聚焦 Messaging **74/74**、Bridge **106/106**；部署／双语清单／CI 资源静态门禁 **108/108** 通过。恢复仍线性扫描历史，不能替代真网重启或大规模启动性能证据。
- [x] **B-3 入站持久化修复最终完整本地 .NET 回归（历史时点）。** 当时串行运行中，38 个可执行测试程序集合计 **3007 通过／0 失败／4 跳过（3011）**，1 项为未提供原生执行器路径的 opt-in 测试，3 项为实时 SDK；日志为 `artifacts/b3-durable-inbox-2026-11-17/test-solution-serial.log`。聚焦与真实 RPC 计数均包含在全量中，不能重复累加；未触发 CI、部署或真实证明，恢复线性扫描尚无大规模性能验证。

- [x] **B-2 验收／恢复与 CI 资源边界调整后的最终完整本地 .NET 回归。** 当前串行运行中，38 个可执行测试程序集合计 **3011 通过／0 失败／4 跳过（3015）**，1 项为未提供原生执行器路径的 opt-in 测试，3 项为实时 SDK；日志为 `artifacts/b2-live-readiness-2026-11-17/test-solution-serial.log`。聚焦与真实 RPC 计数均包含在全量中，不能重复累加；未触发 CI、部署、广播或真实证明，恢复线性扫描尚无大规模性能验证，B-2 真网验收、B-3 目的链交付与生产 DA 独立恢复及 G 项仍开放。

计数边界：真实 RPC 与共享向量聚焦计数均已包含在完整 .NET 的对应项目中；RISC-V 的 10 项已包含在项目 34 项中；SP1 原生执行器的 1 项已包含在执行器项目 125 项中，不得重复累加为独立总测试数。解决方案含 39 个测试类项目，其中 1 个是 SoftSeal 支持库；另有 1 个由集成测试构建的进程隔离 RPC 宿主，因此 `tests/**/*.csproj` 共 40 个。Rust 的 3 个 ignored 不计入 136 项非 ignored 通过数，其实际证明结果单独记录。

## 4. 发布前必须关闭的缺口

- [ ] **B-1（高严重性）：代码／协议子项已完成本地验证；精确候选发布验收保持开放。**
  - 原缺陷是 352-byte public inputs 只绑定 count，RollupHub 按 count 推进队列而不验证 prover 选择的 nonce／txHash。现在 321-byte commitment header 与偏移 284 的 `publicInputHash` 不变，V2 扩为 384 bytes，在偏移 352 追加 `forcedQueueBinding`；历史 V1 非零 forced count 拒绝，不静默重定义旧编码。
  - binding 为 `Hash256("neo-n4/forced-queue/v1\0" ‖ chainId u32 LE ‖ startNonce u64 LE ‖ count u32 LE ‖ 每项 nonce u64 LE + txHash 32B)`。非空集合从真实 L1 head 连续消费，每批最多 256 项；空集合仅允许 `startNonce=0、count=0`。
  - RollupHub 从已验证 storage entry 独立重算 binding；Rust 验证前导位置、canonical Merkle path、连续 nonce 和 txHash；RPC 使用四参数 `submitBatchV2`／`submitAndFinalizeBatchV2`。恶意 queue identity、错误 nonce／txHash、V1 非零消费及回滚均有真实 VM 负向回归。
  - 本节列明的本地 .NET、Rust、跨语言与真实证明结果已通过，但不等于已部署或正式 CI 通过。关闭发布项仍要求 G-1 的精确候选冻结与审阅、G-2 独立审计、G-3 部署演练及 G-5 的候选 commit 正式 CI 门禁。
- [ ] **B-2（中严重性）：代码子项已本地验证；生产 DoS 策略与真网验收保持开放。**
  - 合约默认 fee 仍为 0，仅限开发路径；生产 `neo-hub-deploy` 现要求正数 fee，部署后执行 `setFee` 并以 `getFee` 读回。费用固定原生 GAS 并存入 RollupHub 自身，无配置 recipient。缺失的 `OnNEP17Payment` 已补齐，拒绝非 GAS、非当前正数等额费用或非交易 sender 的付款。
  - 实测修复了 NeoVM 65536 字节 comparable-item 比较限制和 Neo core 65535 字节单 storage value 限制：现直接检查交易长度，大 entry 使用续块存储，`getForcedInclusion` 重建原 canonical 编码，queue binding 只读根值头部。空／超限交易在链下分配与解析前拒绝；65475／65476 字节分界和最大 102400 字节交易均已由真实 VM 验证。
  - 本地 NeoVM 最大入队 gas 为 **86,994,584,500 datoshi**，小交易为 **106,432,690 datoshi**，只用于说明相对资源边界，不是完整 L1 钱包费用或目标网络价格。内层 102400 字节交易可入队，不代表携带它的外层 L1 调用可装入 Neo 102400 字节交易上限。
  - 关闭 B-2 仍要求在目标网络完成正数 fee readback、有资金收费／回滚、真实 RPC／CLI 压力与费用验收，确认外层交易大小、执行 gas、网络费和持续负载策略。本轮仅完成代码与本地 VM 证据，不宣称 DoS 面已关闭。
- [ ] **B-3（ABI 边界）：代码子项已本地验证；整体发布项保持开放。**
  - 原缺陷是 SharedBridge `sendMessage` 仅保存 raw payload，而 RPC 预期 61-byte canonical message header；sender／targetContract 只在事件中，旧测试又直接预置 canonical storage，导致生产路径未被覆盖。现链上编码与 `MessageHasher.EncodeMessage` 对齐，source L1 = 0、`MessageType.Call = 2`，整数均为 little-endian。
  - payload 上限为 **65474 bytes**，完整 storage value 不超过 **65535 bytes**；null／超限在 nonce 分配前拒绝。RPC 复用 `MessageHasher.DecodeMessage`，拒绝未知类型、raw payload 和 source／target／type／nonce 队列身份错配。ABI 阶段真实 VM **2/2**、Messaging **74/74**、真实 HTTP/RPC **6/6**、完整 .NET **3009 通过／0 失败／4 跳过（3013）** 为历史时点结果。
  - 系统尚未上线，只支持当前 canonical ABI，不提供 raw-payload 或其他旧 ABI 回退。后续修复又关闭了入站消费窗口：Dequeue 只预留，批次持久化成功才确认 deposits／router calls，返回前失败释放，重启从 committed artifacts 重建。恢复扫描全部 durable artifacts，尚无大规模启动性能验证。当前可靠性回归为 Messaging **73/73**、Batch **73/73**、Settlement **173/173**、Persistence **80/80**、Integration **62/62**（真实 RPC **3/3**），最终完整 .NET **3007 通过／0 失败／4 跳过（3011）**。关闭整体 B-3 仍需目的链交付、DA 独立恢复、精确候选部署与独立审计；root publication 不等于目的链交付，本地代码通过不等于生产就绪。

- [ ] **G-1：冻结并审阅精确发布修订。**
  - 当前证据来自 `HEAD` 加未提交工作区，且 `external/neo-vm-rs` 有既有内容修改，不能作为干净发布修订。
  - 关闭条件：确定发布 commit、子模块 commit 和 tag；审阅全部差异；确认 lockfile、manifest 与生成工件无验证后漂移；记录可复现 NEF、manifest、VK、原生二进制哈希。
  - 对应流程：权威清单 §1、§3。

- [ ] **G-2：取得当前修订的独立安全审计与负责人签核。**
  - 本轮是代码修复与本地验证，不是独立审计；2026-10-25 架构评审也只代表其历史时点。
  - 关闭条件：独立安全审计覆盖精确候选修订，合约、prover、watcher/operator、安全负责人完成签核，所有阻断发现有关闭证据。
  - 对应流程：权威清单 §6；历史边界见 [`architecture-review-2026-10-25.md`](../../audit/architecture-review-2026-10-25.md)。

- [ ] **G-3：完成真实 Neo.CLI／dBFT／钱包／有资金部署演练。**
  - SharedBridge 真实 RPC 路径现在实际执行生产 `sendMessage`，但仍是内存链；legacy／fault probes 仍有直接预置 fixture。它们均未使用钱包签名、dBFT、资金或公网节点，operator CLI 的既有预检也不是并发长驻节点或有资金演练。
  - 关闭条件：在与固定 r3e core 对齐的已审阅 Neo.CLI/DBFTPlugin 部署上，从干净状态完成部署、治理初始化、各发布 proof type 的有效批次、存取款、负向路径、重启恢复和交易哈希/状态根留证。
  - 对应流程：权威清单 §4、§5；[`private-network-testing.md`](../../private-network-testing.md)。

- [ ] **G-4：通过四语言实时 SDK 门禁。**
  - 当前 `NEO_SDK_LIVE`、N3/N4 RPC、N4 chain ID 和运营方 fixture 均未配置；完整 .NET 回归仍有 3 项实时 SDK 跳过。本轮也没有执行 Rust、TypeScript、Python 的实时套件。
  - 关闭条件：提供与目标部署匹配的端点、chain ID 和运营方 fixture，执行 `--mode live --require-live --require-all-languages`；四种 SDK 均实际执行各自 3 项测试，保留非零 discovered/executed 计数及离线、实时 JSON 摘要。实时套件只读，不广播交易。
  - 对应流程：[`sdk-conformance.md`](../../sdk-conformance.md)；权威清单 §6。

- [ ] **G-5：在精确候选修订上通过真实证明发布门禁。**
  - 本地 SP1 终端真实证明与错误 public-input hash 拒绝 **2/2**、Gateway 递归证明及 host 验证 **1/1** 已实际执行通过；RISC-V RealNative 仍不提供 PolkaVM validity prover。上述 WSL2 结果不替代精确候选 commit 的正式 CI。
  - 关闭条件：在发布候选 commit 上手动 dispatch `build`，使 workspace release、terminal batch proof、recursive Gateway proof 三条 `sp1-release-gates` 全部真实通过；同时要求 `riscv-guest-freshness` 通过。mock/dummy、过期 nightly 或 release dispatch 中的跳过均不能替代。
  - 对应流程：[`testing-approach.md`](../../testing-approach.md)；权威清单 §2、§6。

- [ ] **G-6：关闭生产 DA、密钥治理和迁移演练证据。**
  - 当前本地测试没有提供生产 NeoFS/L1/DAC 凭据、独立取回验证、HSM/KMS 托管证明或不可升级合约迁移演练。
  - 关闭条件：按发布 DA profile 验证独立取回与不可用时的 fail-closed 应对；复核 owner/council 阈值、timelock、HSM/KMS；演练治理提案、暂停、SharedBridge 迁移、seal、新套件切换及资产/根对账。
  - 对应流程：权威清单 §4、§5、§7；`IMPLEMENTATION_STATUS.md` 的 operator-supplied 边界。

- [ ] **G-7：完成生产形态的备份恢复与运维应急演练。**
  - RocksDB 单元和 CLI 测试已经覆盖安全恢复算法，但不等于真实节点布局下的停机、恢复、重启和告警演练。
  - 关闭条件：在隔离的已审阅节点副本上演练 checkpoint、归档、恢复、回滚、节点重启和状态对账；确认无关节点文件保留，并记录恢复时间、日志和负责人签核。
  - 对应流程：[`persistence.md`](../../persistence.md)、[`INCIDENT_RESPONSE.md`](../../INCIDENT_RESPONSE.md)；权威清单 §5、§7。

- [ ] **G-8：复核历史测试网的 SharedBridge 治理重定向。**
  - `IMPLEMENTATION_STATUS.md` 记录链 `20260716` 的配置仍指向 legacy SharedBridge，需要治理 retarget 或新链注册；本轮未进行实时链上复核。
  - 关闭条件：若复用该链，完成指向 fixed SharedBridge 的治理 retarget 并留存 HALT、readback 和存取款 smoke；若注册新链，则记录新链精确部署与配置证据，不能沿用旧链结论。
  - 对应来源：`IMPLEMENTATION_STATUS.md` 的 Public testnet evidence 和未关闭 operator gates。

## 5. 非阻塞工程改进

- [x] **提供可重复的 Windows 原生验收入口。** 新增 `scripts/ci/verify_riscv_zkvm_local.ps1`，自动定位 Cargo／.NET、构建原生库、复制 RISC-V DLL 并设置测试环境变量，退出时恢复调用者环境，成功时输出工件 SHA-256。本机实测 RISC-V **34/34**、执行边界 **15/15**、proving seams **51/51**、SP1 settlement **8/8**，`PATH` 与两个原生测试变量的恢复检查通过。该入口不替代真实证明、实时节点或 CI 发布门禁。
- [x] **定位并复核本机的强制 NuGet 还原。** .NET SDK `10.0.115` 的异常堆栈位于 `NuGetEnvironment.GetFolderPath` → `XPlatMachineWideSetting`；当前宿主进程没有继承 `ProgramData`、`ProgramFiles` 等机器级目录变量，旧 MSBuild 工作节点又复用了该环境，不是项目包引用缺失。仅给新命令补变量仍会命中旧节点；本机可用以下 PowerShell 命令只修复当前进程环境、清理旧节点并执行默认并行强制还原：
  ```powershell
  $env:ProgramData = 'C:\ProgramData'
  $env:ProgramFiles = 'C:\Program Files'
  $env:ProgramW6432 = $env:ProgramFiles
  dotnet build-server shutdown
  dotnet restore Neo.L2.sln --force -p:NuGetAudit=false --nologo
  ```
  上述完整解决方案命令已实测通过，未使用 `-m:1`，也未修改 `external/neo`、`global.json`、CI 或 NuGet 配置。该结论只覆盖本机当前源码与现有缓存；固定发布修订仍需在干净机器或容器上独立完成依赖还原，不能把 Windows 原生验收入口的 `--no-restore` 当作干净安装验证。
- [x] **保留机器可读的分阶段验收摘要。** [`release-readiness-evidence-2026-11-16.json`](../../audit/release-readiness-evidence-2026-11-16.json) 的原 `verification` 对象保留早期历史边界；新增 `b1ForcedQueueClosure20261117` 记录最终 .NET **2991 通过／0 失败／3 跳过（2994）**、Rust 五包 **136 通过／0 失败／3 ignored**、终端 **2/2** 与 Gateway **1/1** 真实证明、当前工件 pin 及日志 SHA-256。CI run URL、实时部署证据和独立审计证据仍为 `null`；该摘要不把本地工作区或提交提升为正式候选 CI 通过或发布批准。
- [x] **固定早期工作区时点的内容基线。** 新增 [`release-candidate-content-manifest-2026-11-16.json`](../../audit/release-candidate-content-manifest-2026-11-16.json)，记录主仓库每个变更／新增文件的 SHA-256、所有子模块的精确 commit、dirty 子模块文件清单及聚合 `contentSetSha256`，用于发现验证后的内容漂移。这是早期 63 文件时点清单，不是当前最终候选清单，本轮未刷新；该基线未创建 commit 或 tag；`external/neo-vm-rs` 的既有 dirty 内容只盘点、未审阅，`cleanReleaseCandidate` 保持 `false`。

## 6. 不能从当前结果推出的结论

1. **0 失败不等于所有测试都执行。** 最新完整本地 .NET 回归有 4 项条件跳过：1 项未提供原生执行器路径的 opt-in 测试和 3 项实时 SDK 测试。
2. **真实 RPC 不等于完整节点部署。** 本轮没有验证 Neo.CLI、钱包、共识、资金或公网环境。
3. **原生执行不等于有效性证明，本地证明也不等于发布门禁。** 34/34 与 125/125 只证明原生边界；本地 SP1 终端 **2/2** 与 Gateway 递归 **1/1** 已实际执行并通过，但不能据此推出精确候选正式 CI、PolkaVM validity prover 或生产部署验收已通过。
4. **历史测试网不等于当前修订部署。** 旧部署记录必须按精确 commit、合约哈希和治理配置重新核对。
5. **本地通过不等于生产就绪。** 独立审计、实时 SDK、精确候选正式证明 CI、DA、密钥、迁移、运维和发布签核仍有独立关闭条件。

## 7. 建议关闭顺序

1. 冻结发布候选修订，审阅当前工作区及子模块差异，生成可复现工件清单。
2. 在精确候选 commit 上运行真实 SP1/Gateway 证明、RISC-V guest freshness 和完整 CI 发布矩阵。
3. 部署真实 N3/N4 候选环境，完成 Neo.CLI/dBFT/有资金演练与四语言实时 SDK 门禁。
4. 完成 DA、密钥治理、迁移、备份恢复和应急演练，再提交独立审计与各负责人签核。

## 8. 本轮关键复验命令

在 Windows PowerShell 的仓库根目录，运行以下入口复验本机原生路径；默认使用 Release 配置。工具不在 `PATH` 时，可用 `-CargoPath`、`-DotnetPath` 显式指定。脚本自动复制 DLL 和设置测试环境变量，退出时恢复调用者的 `PATH` 及两个原生测试变量：

```powershell
.\scripts\ci\verify_riscv_zkvm_local.ps1
```

该入口运行聚焦原生门禁，不生成真实 SP1／Gateway 证明，也不替代完整解决方案回归或发布 CI。

真实 RPC 聚焦验收不需要上述原生环境变量：

```powershell
dotnet test tests/Neo.L2.IntegrationTests/Neo.L2.IntegrationTests.csproj `
  --filter 'FullyQualifiedName~UT_RpcMessageRouter_RealNode'
```
