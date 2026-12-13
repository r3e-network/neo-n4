# 中文版本：Implementation Status

> 对应英文文档：[IMPLEMENTATION_STATUS.md](../../IMPLEMENTATION_STATUS.md)
> 维护规则：英文文档发生结构、命令、路径、接口、合约数量、测试证据或安全结论变更时，本中文版本必须同步更新。

## 本页用途

这份文档是模块实现状态和生产缺口矩阵。中文版本用于审计实现覆盖、剩余门槛和测试证据。

## 部署与证明选择（§3.2、§14.2）

默认六份合约支持 Multisig 与 SP1。离线清单覆盖实时部署按顺序执行的 19 项操作，
实时命令还要求指定紧急委员会。提交前应核对目标链上的排序器、签名门槛或 SP1 验证密钥。
Optimistic 安全等级允许 Zk 证明。当前 RollupHub 未接入挑战窗口，Optimistic 证明仍限本地实验。
CLI 和 RPC 客户端在签名前会拦截不支持的证明、空证明和过大的承诺。
RPC 提交、验证器和审计共用 V2 公开输入校验。CLI 支持通过 `--public-inputs`
读取规范的 384 字节文件。若只提供单独哈希且强制包含数量大于零，必须依靠 L1 模拟核验队列。
详见[启动指南](launching-an-l2.md#选择目标链支持的证明)。

## 桥接映射（§11.2、§14.2）

`deploy-bridge-adapter` 离线检查平台资产标识和精度。双链都通过预检后才签名，
两份签名齐备后才提交 L1。L1 映射回读一致后再提交 L2，并核对双向查询和精度。
两笔交易独立结算，异常后需先检查交易哈希，再按缺失的一侧补交。

`neo-bridge withdraw` 要求 L2 RPC 报告批次已最终确认，并按批次提款根核对
整条 Merkle 路径。可指定独立查询的提款根，并在指定的 L1 网络模拟执行未签名脚本。
`audit-withdrawal` 区分证明结构、包含关系与批次最终性，详见[钱包集成](./wallet-integration.md)。

## 链初始化与注册

`Neo.Stack.Cli`（§14.2）保护已有配置，按配置选择 DA 模式。创世初始化、注册、
`CanonicalSettlementPipeline` 与 `Sp1SettlementExecutionStack` 读取清单时核对链 ID。
[恢复说明](launching-an-l2.md#复用链目录与核验创世状态)覆盖强制初始化快照和旧清单迁移。
[导入部署报告](launching-an-l2.md#导入部署报告)时保留运维修改，先暂存缺失文件，再逐个原子安装。
显式使用 `register-chain --dry-run` 时不安装配置文件。报告与注册参数中的网络或合约不一致时会在导入前停止。
RollupHub 和 91 字节编解码器统一检查安全等级、DA 与排序器及退出模式。
双参数 `updateChain` 校验外部链 ID 和配置内的链 ID 一致，同时保留单参数入口。
注册确认后，CLI 用一次只读调用在同一快照中核对启用状态、创世根和全部配置字节。
模拟报告仅用于注册预览。本地脚手架测试和注册预览不能证明已完成 L1 部署或 SP1 出证。

## RocksDB 恢复

`RocksDbKeyValueStore` 使用 RocksDB 11.8.1.4423。在确认完整快照或全量替换状态前会检查原生迭代错误。
[单库备份与恢复](persistence.md#备份与恢复)支持精确目录、只读表校验和 ZIP 的 SHA-256 摘要。
各持久化库与证明工件的恢复点仍需由运维方协调。

## 原生执行边界

`Sp1StatefulBatchExecutor` 每次执行前核对可执行文件摘要，完整验证收据、Gas 和出站消息，
在不可变记录落盘后重放状态变更。真实执行测试覆盖 RET 和 RET/ABORT 混合批次。
参见[确定性批次执行器规范](src/Neo.L2.Executor/SPEC.md)。该检查不包含真实 SP1 证明生成。

## 结算恢复

生产对账使用 `RpcPendingBatchFinalizer` 完成链上已验证的 ZK 或多签待处理批次，
在同一笔交易中检查状态并复用链上原始承诺，再回读快照核实终局。仅有待确认交易时继续轮询。

结算对账、检查点修复和 DA 恢复通过内置客户端读取单批次状态与承诺快照。
旧客户端在读取承诺后复查状态，状态改变时保留进度，无法排除读取之间发生同状态替换。

RPC 来源在移除已消费序号前核对 RollupHub 队首与跟踪记录原值，不缓存缺少条目的结果。
结算与强制交易共用 RollupHub 时，客户端在同一次只读调用中取得批次承诺、队首和消费标记，
核对本地见证与交易证明。补交后再次核对批次身份和消费进度。
批次生成器在查询预留记录前保存交易副本，拒绝条目数不一致的来源。
回滚时，批次生成器恢复撤销分支的强制交易序号和哈希。扫描器保留已扫描的 L1 区块游标。
若序号仍被保留分支占用，或缺少支持恢复的强制交易来源，回滚检查点会保留以便重试。

已启用的结算插件在对账前和空闲 15 秒后核对最后一个已对账批次的 L1 状态及承诺。
治理撤销会触发保留分支和规范状态根核对，隔离记录用于识别同一高度的替代批次。

结算插件在治理回滚时校验保留分支，恢复被撤销批次中的存款和调用。内置扫描器补回对应的
nonce 记录，保留原游标。批次生成器释放未完成的预留，从保留分支的下一块重新处理。

批次执行落盘后，`getl1depositstatus` 可查询存款所在批次。离线启动会用已验证的批次恢复索引。
治理回滚需同时恢复执行状态、撤销相关 RPC 数据，完成后才清除回滚检查点。
已发布后回滚的高度在重启后仍返回 `Reverted`，发布替代批次时同步清除撤销标记。
内置消息路由器在独立事务中提交整批消息证明，支持重放补齐缺项并在回滚时核对缺失键。
ZK 宿主将终局批次与两类完整证明原子写入 RPC 存储，回滚会核对并发补发和分支变更。
批次保留 L1 的原始证明字节，本地证明清单独立保存。发布与回滚时各接收方的可变输入互相隔离。
终局交易前后与后续轮询均核对完整承诺。内置原子见证库将承诺摘要与终局标记一起保存，
即使发布中断且没有 RPC 索引，重启后仍可核对。对账高度写入会核对历史版本，回滚时移除被撤销分支的摘要。
RPC 可从同一快照返回状态与完整承诺哈希。四种 SDK 支持按具体承诺查询或等待终局。
批次浏览器和提款证明页会拒绝已撤销或已替换的批次，旧节点缺少哈希时提示升级。

`RecoverFromDaAsync` 在批次已落盘时也会恢复证明清单、保留提交交易 ID 并重试终局结果发布。
发布成功后才确认工件可清理。离线启动先完成本地回滚，再交付持久化检查点。
详见[证明见证与结算恢复](persistence.md)。

## 交易暂存层

构建器在追加时固定交易和消息。已取得的集合视图保留原有记录范围，公开读取返回独立数据。
多区块批次追加失败后支持重试同一区块。强制收录路径在封批时一次构建，导入时重新核验。

`ReferenceBatchExecutor` 在写入前验证时间线并预解码内置执行器的交易。
自定义交易和可变哈希在状态回调前独立复制，交易及回执承诺逐笔归并。内置执行器在外部回调后
核对交易 ID，nonce 缓存保存独立的发送方地址。
`NeoBatchTransaction` 在实际状态根路径核验完整前状态，通过 `IBatchStateBinding<T>`
将收件箱和根计算器绑定到私有快照。计算后状态根前冻结快照，确认原始状态未变后整批提交。
RocksDB 按键合并快照，在写锁内逐项核对全部实时状态，再同步写入差异。即使没有写入也要核对完整状态。
失败时丢弃暂存的收件箱与交易写入并释放 nonce。自定义执行器与外部 I/O 的边界见
[执行器规范](src/Neo.L2.Executor/SPEC.md#交易暂存与提交)。

`ExecutionStateTransaction` 将待提交的变更和底层扫描结果按键合并。内存与 RocksDB 后端对所有暂存过的键
核验原值，包括相互抵消的写入。提交冲突不会发布部分变更。非原子后端依赖补偿恢复，失败时会保留全部错误。
详见[执行器规范](src/Neo.L2.Executor/SPEC.md#交易暂存与提交)。

## 状态根与存储快照

`MerkleStatePostStateRootOracle` 和 SP1 状态见证路径按键序单次扫描计算状态根。单键证明只保留路径上的兄弟哈希，
核验时检查路径上应当复制的末尾节点。根和证明的编码保持不变。RocksDB 关闭后，已有迭代器仍能完成原快照，
新操作会被拒绝。重新打开数据库前需要释放所有迭代器。

## 持久化 devnet

`tools/Neo.L2.Devnet` 指定 `--data-dir` 后将状态、委员会、RPC 记录和 DA 内容保存到 RocksDB。
批次数为 0 时只读核验全部批次的证明、DA、存款索引、连续性和当前状态，正数时核验后处理未完成的提交并追加单区块批次。
执行器和实际生效的标签保存在 `rpc-proofs`。NeoVM 还会核对原生状态。证明绑定实际消费的 L1 存款。
`--executor counter` 执行两次计数器更新并发出跨链消息，提款由桥接处理器暂存。
参见[持久化与恢复](persistence.md)和 `UT_DevnetRestart`。

## 最新批次与客户端

[网页浏览器](sdk/web-explorer/README.md)内置 TypeScript SDK，支持批次和存款查询、提款包含性验证、连续性审计、生成存款和水龙头命令。四种 SDK 均核对结构化批次字段与承诺字节。

RPC 插件在 §14.1 的 10 个规范接口之外提供 `getlatestbatchnumber`，支持完整的无符号 64 位批次号。四种 SDK 支持最新批次查询、带总时限的最终确认轮询和自定义 HTTP 请求头。批次查询会补全缺失的状态名称，并拒绝未知状态码和互相矛盾的状态信息。详见 [SDK 使用说明](sdk/README.md)。在线节点仍需单独验证。

## 中文摘要

- 对应文件：IMPLEMENTATION_STATUS.md
- 中文路径：docs/zh/IMPLEMENTATION_STATUS.md
- 适用范围：Neo N4 项目的文档、架构、模块、工具、合约、测试或审计证据的一部分。
- 一致性要求：术语、项目路径、命令、合约名称、模块名称、测试名称和安全结论必须与英文源文件保持一致。
- 生产完备要求：如果英文源文件声明某模块已完成、已验证、已部署演练或已通过测试，中文版本不能降低或扩大该结论；必须同步记录同样的前提和限制。
- 生产部署要求显式 M-of-N GovernanceController，并对 SettlementManager 执行不可逆 lock；
  hot owner 不能再重接 proof/DA/message 安全依赖或直接回滚。异常 finalized-head 回滚必须
  精确绑定 proposal payload、达到 threshold、经过 timelock 且只能消费一次。
- `Neo.Plugins.L2Settlement` 会在任何执行或 DA 副作用前校验前序 batch、连续区块范围和
  pre/post state root；ChainRegistry 会把同一个非零 genesis root 与 chain config 原子注册并
  永久禁止替换，batch 1 的提交/终局和 off-chain 重启都必须先交叉验证该 L1 trust anchor。
  正常提交和独立 DA 恢复在执行前检查此前已提交的同类型 L1 序号。内置存储在原子写入见证时核对历史版本。
  强制交易区间跨批次严格递增。中断的回滚先校验保留分支和归档分支，再恢复执行状态。
  检查点恢复在修复状态前丢弃版本已变化的扫描结果，按历史版本刷新 RPC 存款索引。
  生产组合还要求 witness 与 forced-inclusion event cursor 都由显式
  durable store 提供。重试仍通过不可变工件和原子状态提交恢复，测试/自定义 `Wire` 保留
  caller-owned 依赖注入边界。
- 合并后的 `RollupHub` 通过 `setFee` / `getFee` 管理生产 spam control，费用 token 固定为 Neo N3
  原生 GAS；不再有 `SetGasToken`、`SetFeeRecipient` 或可配置 recipient，费用留存在 RollupHub。
  合约默认 fee 为 0，仅供开发；生产 `neo-hub-deploy` 强制正数 fee，执行设置并以 `getFee` 读回验证。
  `OnNEP17Payment` 只接受交易 sender 支付的等额原生 GAS；enqueue 以经过 witness 的
  `Runtime.Transaction.Sender` 作为提交者，不把入口 script hash 当成 EOA。nonce/entry 与 consume
  重放标记采用外调前写入、FAULT 原子回滚，避免恶意回调复用状态。大 entry 使用续块遵守 Neo core
  65535 字节单值上限，`getForcedInclusion` 的 canonical 编码与 V2 队列绑定不变。
- SharedBridge `sendMessage` 现保存与 `MessageHasher.EncodeMessage` 完全一致的 canonical message：
  L1 source chain 为 0，`MessageType.Call = 2`，多字节整数 little-endian，固定头 61 bytes。
  单条 payload 最大 **65474 bytes**，完整 storage value 不超过 65535 bytes；null／超限在 nonce 分配前
  拒绝。`RpcMessageRouter` 复用 `MessageHasher.DecodeMessage`，核对 source／target／type／nonce；
  系统未上线，仅支持当前 SharedBridge canonical ABI，缺方法、FAULT 或畸形响应直接失败，无旧 ABI 回退。
  入站 deposits 与 router calls 统一采用 reserve → durable persist → confirm／release；重启接受新区块前
  从 committed canonical artifacts 重建消费状态。分次配置保留两个来源，释放失败会阻止新预留。
  同一分支持久化成功后重试从消息确认继续。插件拒绝回调嵌套写入，在释放预留前核对回滚目标。
  启动检查随批次扫描逐条执行。内置路由器保留序号和已核验的调用摘要，自定义路由器收到完整快照。
  恢复当前扫描全部 durable artifacts，启动成本随历史线性
  增长，未做大规模性能验证。真实 RPC 测试实际执行 `sendMessage`，并覆盖无回退和 VM 故障；它仍是内存链，
  不证明目的链交付或 DA 独立恢复。
- 2026-12-13 [本地双节点联调](sdk-conformance.md#隔离的-n3-与-n4-节点)启用了原生执行器和 RISC-V 宿主。
  38 个 .NET 测试程序集共 **4471 项**，**4471 通过、0 失败、0 跳过**。4 项 .NET SDK 真实环境测试
  （N3 节点、N4 节点、类型化查询、承诺终局）使用回环地址上的 N3/N4 NeoSystem 及预置的 N4 RPC 样本。
  发布仍需运营方端点和部署夹具。英文测试矩阵按 `artifacts/goal-sdk-commitment-http/final-r2.log`
  中解决方案运行结果统计，未重复计入此前的四语言 SDK 矩阵。
- 2026-11-17 B-2 验收／恢复回归及证明 CI 资源边界调整后的最终串行全量运行发现 **3015 项**：
  **3011 通过、0 失败、4 条件跳过**；其中 1 项真实原生 executor 未提供路径，3 项为精确部署
  live SDK 测试。本轮未提供原生执行器环境，不能与 B-1 另行提供该环境的历史结果混称。
  聚焦 Messaging **74/74**、Bridge **106/106**、Neo.Hub.Deploy **108/108**。历史结果以
  `artifacts/b2-live-readiness-2026-11-17/test-solution-serial.log` 为准。
- [B-2 小规模真网验收清单](./audit/b2-live-acceptance-2026-11-17.md)规定隔离环境、精确候选
  commit、并发 1、最多 8 笔成功付费入列及最长 10 分钟的初始上限，不表示真网验收已完成。
  真实 SP1／Gateway 证明已取消周期排班，只在发布负责人批准后手动 release dispatch；普通
  PR／master 保留轻量 encoding gate 并要求昂贵矩阵 skipped。既有只读 SDK 排班不变。
- CI 会从硬编码的 `https://github.com/r3e-network/neo.git` fetch `r3e/neo-n4-core`，而不
  信任 PR 可修改的 submodule `origin`，并验证 `external/neo` gitlink 是其祖先；
  任何只存在于临时 feature branch、尚未发布到官方 R3E core 分支的引用都会 fail closed。
- P1-1 RPC/SDK ABI 已按 `doc.md` §14.1 对齐：官方 RpcServer 网络级注册端口可通过真实 HTTP 暴露 10 个规范方法与 state-root 重载；四 SDK 统一 u64 十进制字符串、链与请求身份绑定以及 JSON-RPC id/version 校验。该证据仅为本地集成测试，不代表公网部署。
- Phase 4 本地执行闭环现由 `Sp1SettlementExecutionStack` 固定组合：同一持久状态库的
  genesis root、完整 `NEO4STW1`、独立审阅 SHA-256 锁定的
  `neo-zkvm-executor`、原子状态库、持久 proof queue、program VK 与 ZK profile。
  native binary 与 SP1 guest 调用同一 Rust execution core；真实 C#→Rust gate 会执行已
  bootstrap 的 Neo genesis 交易，并在不修改状态的前提下拒绝错误请求哈希、语义、
  post-state root 或 public input。settlement 必须先原子持久化并按字节验证不可变 proof
  artifact，再从该 artifact 重放完全相同的 transition，并以完整 pre-state snapshot 执行
  一次原子 `CompareExchangeAll`；并发 writer 只能有一个成功。幂等重试和启动恢复会修复
  artifact/state 交接处的崩溃窗口。content-addressed SP1 queue 使用 `0700` 目录、`0600`
  工件、16-GiB/64-task 硬上限；只有 `SettlementFinalized` 持久化并发布 hash-bound ack 后，
  daemon 才幂等清理 request/proof/VK/public-values/result/archive，禁止 TTL 提前删除。
  普通 PR/`master` CI 只强制快速 SP1 兼容性汇总门禁，并要求昂贵真实证明矩阵保持
  skipped；发布候选须手动 `workflow_dispatch` 三条 `sp1-release-gates` lane（workspace
  release、terminal batch proof、recursive Gateway proof），禁止 mock/dummy。N4 genesis V1
  不允许转换中增删替换合约 descriptor，未覆盖语义 fail closed。该证据仍是本地/CI 证据，
  不代表已有同版本公网部署或独立审计。

## 阶段成熟度矩阵

各列彼此独立；设计和代码完成不代表已有同版本部署，更不代表生产完备。

| 阶段 | 目标 | 设计/规范 | 代码形态 | 集成路径 | 密码学强制 | 当前版本部署证据 | 生产完备 |
| ---- | ---- | :-------: | :------: | :------: | :--------: | :--------------: | :------: |
| 0 | 侧链 PoC | ✅ | ✅ | ✅ 本地 devnet | N/A | ❌ 无同版本公开部署 | ❌ |
| 1 | NeoHub v0 + 共享桥 | ✅ | ✅ 26 项目 / 24 生产 | ✅ planner + runtime | 🟡 取决于安全档 | ❌ 无同版本审阅部署 | ❌ |
| 2 | 批次结算 | ✅ | ✅ | ✅ 本地端到端 | 🟡 取决于多签/乐观/ZK 档 | ❌ 无同版本审阅部署 | ❌ |
| 3 | 乐观挑战窗口 | ✅ | 🟡 受限可执行 v4 | 🟡 单笔 Counter 状态转移 | 🟡 仅精确注册 v4；通用 NeoVM fail closed | ❌ 无同版本审阅部署 | ❌ |
| 4 | NeoVM2 / RISC-V ZK 有效性 | ✅ | ✅ PolkaVM profile + 精确语义 SP1 profile | ✅ native C#→Rust + terminal proof 本地/CI 门禁 | ✅ `Sp1StatefulNeoVmV1` native/guest 对等、固定 Groth16 验证器、绑定与篡改拒绝；PolkaVM validity 仍需匹配 prover | ❌ 缺少审阅后 NEF/VK 部署证据 | ❌ |
| 5 | Neo Gateway 证明聚合 | ✅ | ✅ aggregator + 持久 outbox | ✅ 原子结算发布路径 | 🟡 SP1 有效性档强制；attested/Merkle 档信任不同 | ❌ 缺少同版本真实执行部署 | ❌ |
| 6 | Neo Stack CLI / 模板 | ✅ | ✅ 12 条命令 | 🟡 三条钱包门禁命令输出运维计划 | N/A | ❌ 无同版本运维部署记录 | ❌ |

图例：✅ 当前版本已有证据 · 🟡 部分完成或依赖档位/配置 · ❌ 缺失 · N/A 不适用。
在独立审计、可复现发布工件、精确版本部署记录、线上正负向冒烟测试及
[`SECURITY.md`](../../SECURITY.md) 的运维要求全部满足前，任何阶段都不能标记为生产完备。

## 维护检查清单

- 英文源文件新增章节时，在这里补充对应中文章节或中文摘要。
- 英文源文件新增图表、SVG、Mermaid、流程图或架构图时，必须在 docs/zh/figures/ 下补齐同名中文图表。
- 英文源文件新增命令时，中文版本必须保留可复制命令，并说明 Windows / WSL2 前提。
- 英文源文件新增安全结论时，中文版本必须保留风险等级、影响范围、修复状态和验证证据。
- 英文源文件新增外部依赖或链上前提时，中文版本必须保留相同前提，不能把未验证的公网部署写成已完成。

## 同步状态

本文件已作为 IMPLEMENTATION_STATUS.md 的中文对应版本纳入仓库级本地化覆盖检查。后续修改由单元测试强制要求中文 counterpart 继续存在。
