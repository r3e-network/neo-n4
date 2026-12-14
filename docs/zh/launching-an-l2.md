# 在 Neo Elastic Network 上线一条新 L2 链

本指南把运维者从 `git clone` 一路带到一条已注册、产出批次的 L2 链。同时记录每个
"插入点" —— 不分叉框架就能定制按链特有的逻辑。

框架把每条 L2 视作独立执行内核 + 统一 NeoHub 注册。自定义链在*配置*(chain id、
DA 模式、proof type、排序器模型)和*注入组件*(交易执行器、DA writer、证明者、
排序器源)上有差异。其它一切 —— 结算协议、消息路由、提款验证 —— 都共享。

---

## 最快路径:`new-l2` 组合命令

```bash
# 单条命令:生成 chain.config.json,初始化节点工作目录(data/ logs/ Plugins/),
# 并脚手架出一个自定义执行器项目(csproj + 执行器骨架 + 状态接缝 + tx builder
# + KeyedStateStore 适配器 + README)以及一个并列的 MSTest 项目,带 3 条起步测试。
neo-stack new-l2 --name MyChain --chain-id 1099 --template rollup --output ./my-l2

# 组合命令跑完后,运维侧的 "Next" 输出会指向:
#   1. 对执行器脚手架做 dotnet build + dotnet test
#   2. 用 neo-stack validate 给 chain.config.json 做健全性检查
#   3. dotnet run --project tools/Neo.L2.Devnet -- 5 --config ./my-l2/chain.config.json
#   4. 编辑 MyChainExecutor.cs 把占位 NoOp 替换为真实 opcode
```

要最简单的、可构建 + 可测试 + 可在 devnet 预览的起步路径,用[`new-l2`
组合命令](#最快路径new-l2-组合命令)。要细粒度控制(例如跳过给用
`ReferenceTransactionExecutor` 的链做执行器脚手架),用下面的
[5 命令路径](#快速路径5-条命令拉起一条-l2)。

### 复用链目录与核验创世状态

在仓库根目录执行预览命令。预览使用内置参考执行器，生成的执行器项目有独立测试。
要运行自定义逻辑，需把执行器接入宿主，并选择覆盖该逻辑的证明方案。模板配置本身不保证吞吐量或确认时间。

- `new-l2` 要求执行器与测试目录为空。`create-chain` 会保留已有的相同配置，遇到不同内容时会拒绝覆盖。
  修改配置后，使用 `validate` 和 `init-l2` 继续初始化。初始化会读取配置中的 `daMode`，
  显式传入的 `--da` 必须与其一致。默认的 `rollup` 使用 NeoFS，`zk-rollup` 使用 L1。
  `Local` 仅供本地存储。若填写 `milestonePerBlockMs`，须为正的 32 位无符号整数。
  `validators` 应为公钥字符串数组，每项均不能为空。创建项目时可使用空数组，
  启动排序器前需根据已审阅的节点配置核实公钥与委员会。
- 核对配置后运行 `neo-stack bootstrap-genesis --chain-id 1099 --output ./my-l2`。
  根据受信任的部署记录核对 `genesis-manifest.json`。注册时默认读取链目录内的清单，
  也可用 `--genesis-manifest` 指定路径。显式提供的 `--genesis-state-root` 必须与所选清单一致。
- 注册命令和两条结算构建路径都要求清单中的 `chainId` 非零且与目标链一致。
  对仅含创世根的旧清单，先独立核实链身份和根，再补充链 ID。读取器接受 camelCase 或 PascalCase，
  拒绝重复字段和同时使用两种名称的字段。若填写 `schemaVersion`，其值必须为 1。
- 使用 `--force` 复核前先停机。已有清单时，命令会保留根已发生变化的数据库并报错。
  若非空 RocksDB 没有清单，`--force` 会在 `data/state.before-genesis-<id>` 保存快照后替换原数据，
  操作前请核对目录。`--ephemeral` 只写清单，状态保留在内存中，遇到非空的 `data/state` 目录会拒绝执行。

### 导入部署报告

`init-l2 --from-deploy-report` 和 `register-chain --from-deploy-report` 都可能安装配置文件，
只读预览请用 `register-chain --dry-run --from-deploy-report <file>`。
如果显式指定网络魔数、注册合约、验证器、桥或消息适配器，必须与报告一致。
可以选用同一网络的其他 RPC。若需要单独配置合约，请省略报告并提供全部四个哈希。
先核对目标网络和链。报告须包含匹配的 `l2ChainId`、
HTTP(S) RPC 地址，每个合约只允许一条有效部署记录。`blockIndex` 缺失或为 null 表示部署高度未知。

若报告标有 `dryRun: true`，或包含模拟部署记录，只能通过 `register-chain` 预览。
这类预览不会写入部署文件。`init-l2` 和 `register-chain --broadcast` 会拒绝模拟报告。

导入非模拟报告时，命令会先核对 `l1.deployed.json`、`l1.wireproduction-notes.json`，
以及各插件的 `config.json` 和 `config.from-deploy.json`。JSON 内容等价的文件会原样保留。
若发现差异，请将审阅过的 `chain.config.json` 复制到新链目录，在那里导入报告并比对配置。
逐项核对指标端口、最终确认深度等定制设置，切勿为强制导入而删除在用配置。

缺失的文件会先在目标目录暂存，再逐个原子安装。若发布过程中断，请保持节点停机，
使用相同输入重新执行命令以补齐文件。原子性仅适用于单个文件。报告本身无法证明合约当前可用或注册交易已经成功。

## 快速路径:5 条命令拉起一条 L2

```bash
# 1. 从模板生成 config(rollup / zk-rollup / validium / sidechain)。
neo-stack create-chain --chain-id 1099 --template rollup --output ./my-l2
# 每个枚举字段填写一个名称，例如 L2RollupMode。
# 即使只生成计划，注册命令也会核对 --chain-id 和配置文件中的 chainId。
neo-stack validate ./my-l2/chain.config.json

# 2. 核对 Neo.CLI 配置的 ValidatorsCount 与创世 StandbyCommittee，使其与链配置中的 validators 一致。
neo-stack init-l2 --chain-id 1099 --output ./my-l2 \
    --node-config /secure/reviewed/sequencer-config.json \
    --batcher-node-config /secure/reviewed/batcher-config.json

# 3. 打印 L1 注册计划(在许可制准入阶段或治理批准的半许可 / 无许可模式下跑)。
#    不带 --operator/--verifier/--bridge/--message:仅打印计划。
#    带这四个 UInt160 哈希以及审阅后的非零创世状态根：
#    输出需要一并提交的规范 91 字节 configBytes 与不可变根。
neo-stack register-chain --chain-id 1099 --output ./my-l2 \
    --operator <hash> --verifier <hash> --bridge <hash> --message <hash> \
    --genesis-state-root <authenticated-non-zero-UInt256>

# 4. 打印 bridge adapter 部署计划(每条新链一次性)。
neo-stack deploy-bridge-adapter --chain-id 1099 --output ./my-l2

# 5. 把经审计的 Neo.CLI + DBFTPlugin 部署放到 ./my-l2/node，并把 release
#    prove-batch 放到 ./my-l2/prover。每个命令监督一个真实子进程并保持前台附着，
#    因此应分别在独立 service unit 或终端中启动。

# 终端 / 服务 A：dBFT sequencer 节点。
neo-stack start-sequencer --chain-id 1099 --output ./my-l2 \
    --neo-cli ./my-l2/node/Neo.CLI.dll

# 终端 / 服务 B：独立 SP1 prover daemon。
neo-stack start-prover --chain-id 1099 --output ./my-l2 \
    --prover ./my-l2/prover/prove-batch

# 终端 / 服务 C（可选）：专用 batcher follower。必须使用独立 Neo.CLI 部署根目录
# 和数据目录，禁止两个节点进程共享同一个数据库。
neo-stack start-batcher --chain-id 1099 --output ./my-l2 \
    --neo-cli ./my-l2/batcher-node/Neo.CLI.dll \
    --data-dir ./my-l2/batcher-data
```

注册、桥接映射和批次提交都支持离线预览。显式指定 `--broadcast` 时，请提供
`--rpc <url>` 和 `--expected-network <magic>`。桥接映射使用对应链的参数前缀。
发送端先核对网络、预执行并估费，再签名、广播并等待所有执行记录返回 HALT。
若确认超时，请先按交易哈希查询状态再决定是否重试。内置签名器从
`NEO_N4_OPERATOR_WIF` 读取 WIF。生产 HSM/KMS 接入方式见
[外部签名命令协议](./operator-signer-command-protocol.md)。

#### 注册回读与数据可用性

注册交易返回 HALT 后，CLI 用一次只读调用，在同一份 RollupHub 状态快照上核验
`isActive`、`getGenesisStateRoot` 和 `getChainConfig` 的全部 91 字节。
治理更新可以在保留创世根的同时改变配置。如果回读失败，请先查交易哈希和当前链上状态，再决定是否重试。

| 退出码 | 注册回读结果 |
| --- | --- |
| 15 | 链未启用或尚未注册 |
| 16 | 创世根与提交值不同 |
| 17 | 回读失败或返回格式无效 |
| 18 | 链上配置与提交的 91 字节不一致 |

修改配置前先检查已部署合约的清单。支持 §3.2 接口的版本可调用
`updateChain(chainId, configBytes)`，链 ID 必须与配置内的值一致。
兼容入口 `updateChain(configBytes)` 从配置中读取链 ID。直接调用两种入口都需要所有者授权，
治理锁定后两者均不可用。更新配置不会修改创世根。

`validate` 和 `register-chain` 会拒绝 RollupHub 无法注册的数据可用性组合。
Validity 只能使用 L1。Validium 可使用 NeoFS、External 或 DAC。
Sidechain、Settled 和 Optimistic 可使用全部四种公开模式。Local 仅用于本地存储。
证明类型还需按目标链已部署的验证器单独检查。

#### 桥接资产映射

运行 `neo-stack deploy-bridge-adapter --chain-id 1099` 可查看五种内置资产的 L2 标识与精度。

普通资产可选 `Nep17`、`Stablecoin` 或 `Rwa`，两端精度均可在 0 到 18 之间独立设置。
平台资产的两端精度须与 CLI 列出的数值一致。SharedBridge 在登记映射和构造治理动作时
都会检查精度，三个布尔标志的编码只能是 0 或 1。升级前，请用 `getMapping` 读取
现有记录并用 `AssetMappingSerializer.Decode` 检查。升级不会改写历史记录。
同一条链上，重新登记已有 L1 资产只能更新标志，不能更改 L2 资产、资产类型或精度。

填写五个映射参数后，离线预览会显示规范的 50 字节映射。以下示例中，
`L1_USDT` 是目标 L1 上的 USDT 合约哈希。预览不访问 RPC，也不读取钱包。

```bash
neo-stack deploy-bridge-adapter --chain-id 1099 --side both --dry-run \
    --l1-asset "$L1_USDT" --l2-asset 0x694b40fda0e039baced2037593504862d7724024 \
    --asset-type PlatformUsdt --l1-decimals 6 --l2-decimals 6
```

开发网广播需指定 SharedBridge 哈希和两侧各自的 RPC、网络魔数与签名参数。
`--l1-wif-env` 和 `--l2-wif-env` 的值是环境变量名。

```bash
neo-stack deploy-bridge-adapter --chain-id 1099 --side both --broadcast \
    --bridge "$SHARED_BRIDGE" \
    --l1-rpc "$L1_RPC" --l1-expected-network "$L1_MAGIC" --l1-wif-env L1_OPERATOR_WIF \
    --l2-rpc "$L2_RPC" --l2-expected-network "$L2_MAGIC" --l2-wif-env L2_OPERATOR_WIF \
    --l1-asset "$L1_USDT" --l2-asset 0x694b40fda0e039baced2037593504862d7724024 \
    --asset-type PlatformUsdt --l1-decimals 6 --l2-decimals 6
```

仅在需要配置原生桥时同时传入 `--l2-owner` 和 `--l2-system-account`。
两侧都通过预执行和费用检查后才请求签名，两份签名齐备后才发送 L1。
L1 确认且 SharedBridge 的映射逐字节匹配、反向索引正确后，CLI 才发送 L2，并核验双向资产查询和两侧精度。

**两笔交易独立结算。** 如果确认或回读失败，请先按输出的交易哈希检查链上记录。
确认只有 L2 缺失时，保留五个映射参数，用 `--side l2` 和 L2 连接、签名参数单独补交，
省略 `--bridge` 及 L1 的连接和签名参数。只操作 L1 时使用 `--side l1`。

##### 签名前核对存款

将 SharedBridge 当前 `getMapping` 返回的 50 字节记录转为十六进制，赋给 `MAPPING_HEX`。
离线演练也可使用上面预览中 `Canonical SharedBridge mapping` 后的十六进制值。
按上述平台 USDT 映射，存入 1,000,000 个 L1 最小单位，对应 1,000,000 个 L2 最小单位。

```bash
neo-bridge deposit --bridge "$BRIDGE" --asset "$L1_USDT" --target-chain 1099 \
    --recipient "$L2_RECIPIENT" --amount 1000000 --mapping "$MAPPING_HEX"
```

`--mapping` 离线检查资产、目标链、启用状态和精度换算。省略该参数会生成相同的调用脚本，
但不会根据映射估算到账量。映射字节不会提交到 L1，签名前仍需核对两条链的当前映射。

SharedBridge 在分配编号和调用代币转账之前检查金额。精度从 8 位降到 6 位时，存入数量
必须是 100 的整数倍，101 会因无法精确换算而被拒绝。N4 genesis V1 单次铸造上限为
`2^128` 个 **L2 最小单位**，超限时可拆为多笔精度符合要求的存款。提款记录中的金额
已经是 L1 兑付量，领取时应保留原值。

#### 批次提交

`neo-stack submit-batch --file <path>` 在本地解码承诺并显示计划调用的方法。
离线检查不验证证明，也不读取目标链状态。Zk 默认一次提交并最终确认。
Multisig 默认提交后进入待确认状态，可加 `--atomic-finalize` 一次完成两步。
RollupHub 限制整份承诺最多 65,535 字节，包含 321 字节的固定头。
可解码但无法提交的批次会显示具体原因，广播模式会在签名前停止。

可离线验证同一批次的 V2 公开输入。将 `BatchSerializer.EncodePublicInputs(artifact.PublicInputs)`
返回的 384 字节单独保存到文件，然后运行以下命令。

```bash
neo-stack submit-batch --dry-run \
    --file ./my-l2/batches/batch-00000042.bin \
    --public-inputs ./my-l2/batches/batch-00000042.inputs.bin
```

离线检查和广播都可使用 `--public-inputs`。CLI 核对与承诺共有的 12 个字段、
强制包含数量与队列绑定的一致性以及 V2 完整摘要，然后从文件提取两个哈希和数量。
同时指定输入文件与单独字段、使用历史 352 字节文件或输入不匹配时返回退出码 6。
`--dry-run` 和 `--broadcast` 互斥。

也可以单独指定 `--l1-message-hash` 和 `--block-context-hash`。强制包含数量为零时，
CLI 可以本地重建公开输入。数量大于零时，仅凭数量无法确定队列内容。请用文件离线核对，
或由广播前的合约模拟核验实时队列。离线检查无法确认当前 L1 队首。

`submit-batch` 生产广播使用四参数 `submitBatchV2` / `submitAndFinalizeBatchV2` ABI：
`commitmentBytes`、`l1MessageHash`、`blockContextHash` 与 `forcedInclusionCount`。
`--forced-inclusion-count` 默认 `0`，最大 256。RollupHub 仅从自身已校验的 storage entries
推导 forced-queue binding，签名端不提供 binding。旧 V1 方法仅供零消费的迁移路径使用，
拒绝非零 forced count。

不依赖 L1 的进程内完整 demo,见 `tools/Neo.L2.Devnet`:

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5
# 5 个批次端到端,真实 KeyedStateStore 连续性,跑后 audit 通过

# 或端到端预览你的运维模板 config(跑后 RPC 快照的 getsecuritylabel 反映 JSON
# 中的 §16.2 维度):
dotnet run --project tools/Neo.L2.Devnet -- 5 --config ./my-l2/chain.config.json

# 把任何东西打到 L1 之前,做 JSON 健全性检查:
neo-stack validate ./my-l2/chain.config.json
# ✅ valid: chainId=1099 securityLevel=Optimistic daMode=NeoFS ...
# (或 ❌ 直接指向出错的字段)
```

---

## 生产 SP1 执行与结算组合

`L2SettlementPlugin.WireProduction(...)` 是 L1 结算的生产 composition root。它会按
明确配置创建 network-pinned RPC sender、settlement client，以及成对的 finalized
forced-inclusion scanner/source/finalizer；私钥由宿主注入的 HSM/KMS signer 持有，插件
配置不得包含 WIF 或私钥。

ZK validity 档不能把 reference executor 传给生产接线。必须先用同一个 caller-owned
持久状态库构造完整 SP1 stack：

```csharp
using var state = new RocksDbKeyValueStore("/var/lib/neo-l2/state");

// 仅首次部署：把经过审阅的 Neo protocol settings 写入这一份状态库。
NeoVMGenesisBootstrap.Run(state, reviewedProtocolSettings);
var observedInitialRoot =
    Sp1StateWitnessSource.InitializeGenesisContractBindings(state);

// batch 1 前把非零 root 写入签名 deployment manifest；每次重启都必须读回比较。
if (!observedInitialRoot.Equals(operatorManifest.InitialStateRoot))
    throw new InvalidDataException("SP1 genesis state root differs from the deployment manifest");

// 把这个精确值与 ChainRegistry config 原子注册；ZK profile、签名部署 manifest 与
// L1 trust anchor 禁止使用不同的根。

var sp1 = Sp1SettlementExecutionStack.Create(
    chainId: 1099,
    state,
    operatorManifest.InitialStateRoot,
    executorPath: "/opt/neo-n4/bin/neo-zkvm-executor",
    executorSha256: Convert.FromHexString(operatorManifest.ExecutorSha256Hex),
    executorScratchDirectory: "/var/lib/neo-l2/executor-scratch",
    proverQueueDirectory: "/var/lib/neo-l2/batches",
    verificationKeyId: operatorManifest.BatchVerificationKeyId);

var forcedSource = settlementPlugin.WireProduction(
    batchPlugin,
    sp1.Executor,
    daWriter,
    proofWitnessStore,
    sp1.Prover,
    sp1.Profile,
    hsmOrKmsSigner,
    forcedInclusionEventRocksDbStore,
    forcedInclusionDeploymentHeight,
    forcedInclusionFinalityDepth: 1,
    knownForcedInclusionNonces: migrationSeed,
    maxAutomaticRetries: 3);
```

`ExecutorSha256Hex` 必须来自已审阅/签名的 release manifest，不能在启动时从同一可变
路径现算并自我背书。每次执行都会边复制边校验 digest，只运行私有 scratch 目录中的
锁定副本；随后校验完整 `NEO4EXR1` 请求、语义、结果、post-state 与 public input，全部
通过后才用一次原子 `ReplaceAll` 提交完整状态。N4 genesis V1 不允许一次 transition
增删替换合约 descriptor，未覆盖的 native/consensus 语义 fail closed；扩大能力必须同步
升级 guest、native executor、VK、链上 verifier route 与跨语言 golden tests。

状态库、signer、DA writer、proof-witness store、forced-inclusion event store 与 queue 都由
宿主拥有并按正常 shutdown 顺序释放。该本地闭环不等于已有同版本公网部署；公开链标注
`securityLevel=3` 前仍需独立审计、精确 NEF/VK 部署及同一组正负向 smoke evidence。

prover queue 是安全边界，不是临时 scratch。Unix 下 queue/archive 目录强制 `0700`，每个
工件为 `0600`，symlink、非当前 owner 或更宽 mode 都 fail closed。watch+archive 默认合计
上限为 16 GiB 和 64 个 content-addressed task，可用 `--max-queue-bytes` 与
`--max-queue-tasks` 调低。禁止 TTL。只有 proof manifest 已持久记录 `SettlementFinalized`，
settlement pipeline 才写入 `<content-hash>.proof.ack`；daemon 校验其 32-byte 内容后才清理
匹配 request/proof 集合。

---

## 加自定义链逻辑(可选)

大多数 L2 链会定制交易在自身上的执行 —— 游戏 rollup 想要快速 counter 自增,
交易所 validium 想要 orderbook 操作,隐私侧链想要证明验证 opcode。框架的接缝是
[`ITransactionExecutor`](../../src/Neo.L2.Executor/ITransactionExecutor.cs) ——
单一方法,按 [`SPEC.md`](../../src/Neo.L2.Executor/SPEC.md) 确定性,接进标准流水线
让封装 / 证明 / 结算 / 欺诈证明都开箱即用。

```bash
# 1. 脚手架一个起步自定义执行器项目(csproj + 执行器骨架 + 状态接缝 + tx
#    builder + KeyedStateStore 适配器 + README,一次到位)。加 --with-tests
#    也输出一个并列 tests 项目,钉死占位 opcode(3 条起步测试:NoOp 成功 +
#    空 tx 失败 + 未知 opcode 失败)。
neo-stack scaffold-executor --name MyChain --chain-id 1099 --with-tests

# 输出(默认 ./samples/executors/MyChainExecutor):
#   MyChainExecutor.csproj
#   MyChainExecutor.cs              ← ITransactionExecutor 带 NoOp 占位
#   IMyChainState.cs                ← 状态接缝 + InMemory 实现
#   MyChainTxBuilder.cs             ← 规范 tx 字节构造器
#   MyChainKeyedStateStoreAdapter.cs← 接到 KeyedStateStore 的生产桥
#   README.md                       ← 5 步定制 checklist
#
# 带 --with-tests,还会有:./samples/executors/MyChainExecutor.UnitTests/

# 2. 脚手架开箱编译 + 测试通过。构建 + 测试:
dotnet build samples/executors/MyChainExecutor /p:NuGetAudit=false
dotnet test  samples/executors/MyChainExecutor.UnitTests /p:NuGetAudit=false

# 3. 编辑 MyChainExecutor.cs —— 把 Opcode.NoOp 替换为你链上的 opcode
#    (IncrementCounter、EmitWithdrawal、EmitMessage、AppSpecificOp、…)。
#    每个 opcode 是偏移 0 处的一字节;其它是 opcode 特有的 body。加 opcode
#    时同步在 UT_MyChainExecutor.cs 中加测试。
```

可作为"真实"自定义执行器参照的工作样例:
[`samples/executors/Sample.CounterChainExecutor`](../../samples/executors/Sample.CounterChainExecutor) ——
3 个 opcode(IncrementCounter / EmitWithdrawal / EmitMessage),按 sender 状态变更、
withdrawal 发出、经规范 `MessageBuilder.Build` 做 L2→L2 消息传递,完整 SPEC.md
确定性。已经过 `ReferenceBatchExecutor` + `KeyedStateRootOracle` + 多签证明者/
验证器在
[`tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs`](../../tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs)
做端到端测试。

脚手架的 `KeyedStateStoreAdapter` 是让你执行器的写入参与 post-state-root oracle
的桥。接好之后,`BatchExecutionResult.PostStateRoot` 反映真实的状态变更(不是
receipt root 的合成 XOR)—— 与直接 `KeyedStateStore` 写入的对等性钉死见
[`UT_KeyedStateStoreAdapter.cs`](../../tests/Sample.CounterChainExecutor.UnitTests/UT_KeyedStateStoreAdapter.cs)。

要看一个自定义执行器跑完整 devnet 流水线(充值 + 状态变更 + receipts + 提款 +
DA + 证明 + 验证 + audit):

```bash
# 在 Sample.CounterChainExecutor 接好的进程内 devnet 跑。每个批次除了照常的
# 一笔充值,还加 3 笔 Counter tx,演练 IncrementCounter(状态变更)、
# EmitWithdrawal(提款通道)、EmitMessage(L2→L2 跨链通道)。
dotnet run --project tools/Neo.L2.Devnet -- 5 --executor counter

# 关注每批次的 "[exec]" 行 —— gas + txRoot + L2-to-L2 root 都来自 Counter
# 执行器的实际输出。跑后 RPC 快照的 "state entries" 计数包含 Counter 写入
# 加上充值带来的 bridge 余额。
```

---

## 模板

`neo-stack create-chain --template <name>` 在十一个起步点中选一个:四个通用基础模板,
外加七条官方弹性链。每个写入不同的 `chain.config.json`(按 `doc.md` §6 + §16.2 设置
chainMode + daMode + proofType + 安全标签):

| 模板         | chainMode        | daMode    | proofType  | SecurityLevel | Exit             |
|--------------|------------------|-----------|------------|---------------|------------------|
| `rollup`     | L2RollupMode     | NeoFS     | Zk         | Optimistic    | Delayed          |
| `zk-rollup`  | L2RollupMode     | L1        | Zk         | Validity      | Permissionless   |
| `validium`   | L2ValidiumMode   | NeoFS     | Zk         | Validium      | Delayed          |
| `sidechain`  | SidechainMode    | NeoFS     | Multisig   | Sidechain     | Permissionless   |
| `dex`        | L2ValidiumMode   | NeoFS     | Zk         | Validium      | Delayed          |
| `gaming`     | L2RollupMode     | NeoFS     | Zk         | Optimistic    | Delayed          |
| `defi`       | L2RollupMode     | L1        | Zk         | Validity      | Permissionless   |
| `social`     | L2RollupMode     | NeoFS     | Zk         | Optimistic    | Delayed          |
| `nft`        | L2ValidiumMode   | NeoFS     | Zk         | Validium      | Delayed          |
| `payment`    | L2RollupMode     | L1        | Zk         | Validity      | Permissionless   |
| `enterprise` | SidechainMode    | NeoFS     | Multisig   | Sidechain     | OperatorAssisted |

`RollupHub.IsProofTypeCompatible` 按 NeoHub §3.2 检查安全等级和证明类型，
链下的 `ProofRouting.AcceptsProofType` 使用同一张兼容表。所有安全等级都拒绝
`proofType: None`。`neo-stack validate` 还会检查默认部署是否包含对应的验证器。
兼容性警告不改变退出码，命令成功后也要阅读输出。

所有模板默认 `sequencerModel: DbftCommittee`(Neo 原生单块终结性)。所有都可在
`create-chain` 之后编辑 —— JSON 是运维者的财产。

覆盖不同用例(通用 DeFi rollup / 游戏链 / DEX validium / 隐私侧链)的开箱即跑
样例 config 见 [`samples/`](../../samples/README.md)。每份样例都通过
`neo-l2-devnet --config samples/<name>.config.json` 端到端验证。

### 选择目标链支持的证明

默认的 `Neo.Hub.Deploy` 方案在 `ZkVerifier` 中注册两种验证器。
提交前请核对目标链的实际部署，尤其是使用自定义方案时。

- **Zk** 由 `Sp1Groth16Verifier` 验证。请对照发布清单检查程序验证密钥。
  `start-prover` 启动 SP1 进程。`rollup` 模板可以保留
  `securityLevel: Optimistic` 并提交 Zk 证明。
- **Multisig** 由 `MultisigVerifier` 验证，适用于 Sidechain 和 Settled。
  使用 `sidechain` 或 `enterprise` 模板时，请检查已注册的排序器和签名门槛。
  委员会负责签名，SP1 进程无法生成这类证明。

**Optimistic 证明目前仅供本地实验。** 兼容表允许 Sidechain、Settled 和 Optimistic
使用这类证明，但当前 `RollupHub.SubmitBatchCore` 尚未接入挑战窗口，会在验证前
拒绝此类批次。单独注册验证器无法启用结算。本地可使用
`OptimisticLocalHostComposition`。生产部署还需要合约开启挑战窗口、裁决争议，
并在最终确认时检查截止时间。

## 架构:自定义逻辑插入哪里

框架的扩展面是一组接口,每条 L2 把自己的实现接到这些接口。样例接线在
`tools/Neo.L2.Devnet/Program.cs`;生产部署在同样的调用点替换为自家类。

```
┌─────────────────────────────────────────────────────────────────┐
│ Settlement(NeoHub)            —— 运维共享、不可变               │
│   ChainRegistry · SharedBridge · SettlementManager · ...        │
└──────────────────┬──────────────────────────────────────────────┘
                   │  IL2BatchExecutor.ApplyBatchAsync
                   │  ITransactionExecutor.ExecuteAsync
                   │  IL2Prover.ProveAsync       ──► IL2ProofVerifier
                   │  IDAWriter.PublishAsync     ──► IDAWriter.IsAvailableAsync
                   │  ISequencerCommitteeProvider.GetActiveCommitteeAsync
                   │  IForcedInclusionSource.DequeueOverdueAsync
                   │  IL2Metrics.IncrementCounter / RecordHistogram / SetGauge
                   ▼
┌─────────────────────────────────────────────────────────────────┐
│ 按 L2 的插入点(你来实现 / 配置)                                 │
└─────────────────────────────────────────────────────────────────┘
```

### 运维者常定制的 6 个扩展点

- **`ITransactionExecutor`** —— 默认:`ReferenceTransactionExecutor`。
  替换以加领域特定 opcode;`neo-stack scaffold-executor` 输出起步,
  [`Sample.CounterChainExecutor`](../../samples/executors/Sample.CounterChainExecutor)
  是工作参照。
- **`IL2Prover`** / **`IL2ProofVerifier`** —— 默认:Multisig /
  Optimistic / Mock-RiscV。替换以走 Stage 2(ZK 有效性):
  `prove-batch daemon`(进程外 Rust 证明者,在
  `bridge/neo-zkvm-host/`)。
- **`IDAWriter`** —— 开发默认:NeoFS 语义模拟(`NeoFsLikeDAWriter`),或在设置
  `--data-dir` 时使用本地持久化存储;`External` 只用 `InMemoryDAWriter`
  支撑测试/演示。生产必须经 `WithProductionBackend` 注入
  `NeoFsRestDAWriter` + `NeoFsRestDAReader`(或等效审阅适配器)并做独立检索校验;
  L1 模式使用带签名确认路径的 `JsonRpcL1DAWriter`。
- **`ISequencerCommitteeProvider`** —— 默认:
  `InMemorySequencerCommitteeProvider`。生产使用 L1-RPC 实现计算目标集合，再通过
  `neo-stack` 把集合提交到 `L2SystemConfigContract`；DBFT 只读取最终确认的原生状态。
- **`IRoundProver`**(仅 Phase 5)—— 默认:`PassThroughRoundProver`。
  替换为 SP1 Compress / Halo2 accumulator / Risc0 fold。

以上都接受 ctor 注入。插件 host 是单一组合根;`Neo.Plugins.L2Metrics.L2MetricsPlugin`
是规范模式 —— "插件 A 暴露 sink,插件 B 经 `WithMetrics(plugin.Metrics)` 读取"。

### 具体定制食谱

```csharp
// 1. 构建你的自定义交易执行器。要么 fork 工作样例
//    (samples/executors/Sample.CounterChainExecutor 已经有 3 个真 opcode),
//    要么脚手架一个新的:
//
//      neo-stack scaffold-executor --name MyChain --chain-id 1099
//
//    N4 的标准路径应接 RiscVTransactionExecutor / NeoVM2-RISC-V。
//    ApplicationEngine 只作为 legacy NeoVM 兼容路径。
var stateStore = new KeyedStateStore();              // 生产:RocksDB 后备
var stateAdapter = new MyChainKeyedStateStoreAdapter(stateStore);
var myExecutor = new MyChainExecutor(
    chainId: 1099,
    state: stateAdapter,                              // 执行器写入流入…
    emittingContract: emittingContractHash);

// 2. 接到插件 host 实例化的批次执行器。
var keyedStateOracle = new KeyedStateRootOracle(stateStore);  // …oracle 哈希的同一个 store
var batchExecutor = new ReferenceBatchExecutor(
    txExecutor: myExecutor,                          // ← 注入
    postStateRootOracle: keyedStateOracle,
    l1Processor: depositProcessor);

// 3. 注入你的 DA writer(例如你写的真实 NeoFS SDK 适配器)。
plugin.WithWriter(new MyNeoFsAdapter(neoFsClient));

// 4. 接好 metrics,让所有自定义组件经同一 sink 发指标。
plugin.WithMetrics(metricsPlugin.Metrics);
```

每个插入点形态相同:`Neo.L2.Abstractions` 中的接口,`Neo.L2.*`(in-memory / mock)
中的默认实现,插件上的注入钩子(`WithWriter`、`WithMetrics`、ctor 参数)。

完整自定义执行器流水线(精确接线形态)的端到端测试:
[`tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs`](../../tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs)。

### 实操样例:写一个自定义 `IDAWriter`

要支持新 DA 层(例如 Celestia、Avail,或自家链下 blob 服务),实现 `IDAWriter`
并把它传给 `L2DAPlugin.WithWriter()`。最小可行实现的解剖:

```csharp
using Neo.L2;

public sealed class CelestiaLikeDAWriter : IDAWriter
{
    private readonly ICelestiaClient _client;

    public CelestiaLikeDAWriter(ICelestiaClient client) => _client = client;

    // 选与你层级匹配的 DAMode 判别码(External=2 是按 Neo.L2.DAMode 给通用第三方
    // DA 层用的)。
    public DAMode Mode => DAMode.External;

    public async ValueTask<DAReceipt> PublishAsync(
        DAPublishRequest request,
        CancellationToken cancellationToken = default)
    {
        // 1. 把 payload 提交给 DA 层;捕获该层的指针
        //    (Celestia:namespace + height + index;NeoFS:container+object id)。
        var pointer = await _client.SubmitBlobAsync(
            request.Payload, cancellationToken);

        // 2. 计算跨层承诺。一律用 Hash256(payload),让 DAAvailabilityCheck 能
        //    跨层比对,无需知道底层原生承诺方案。
        var commitment = Crypto.Hash256(request.Payload.Span);

        // 3. 返回 receipt —— Pointer 必须能经你层的 "按指针获取" RPC 往返。
        return new DAReceipt
        {
            Commitment = new UInt256(commitment),
            Layer = Mode,
            Pointer = pointer.AsMemory(),
        };
    }

    public async ValueTask<bool> IsAvailableAsync(
        DAReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        // 你层的 "是否仍可获取" 检查。许多层暴露 HEAD 风格端点,blob 仍 pin
        // 时返 200。
        return await _client.HeadAsync(receipt.Pointer, cancellationToken);
    }
}
```

然后在插件 host 接好:

```csharp
var dapw = new L2DAPlugin();
dapw.WithWriter(new CelestiaLikeDAWriter(myCelestiaClient));
dapw.WithMetrics(metricsPlugin.Metrics);  // 发出 l2.da.published / l2.da.errors
```

框架的 `MetricsEmittingDAWriter`(`WithMetrics` 调用时自动组合)会包装你传入的
任何 writer,所以你的自定义层与内置 writer 享有同样的可观测性,不用额外接线。

按这一形态实现的参照:
- `Neo.Plugins.L2DA.InMemoryDAWriter` —— 最简单(仅开发/测试)
- `Neo.Plugins.L2DA.NeoFsLikeDAWriter` —— 内容寻址本地模拟器(仅开发)
- `Neo.Plugins.L2DA.NeoFsRestDAWriter` / `NeoFsRestDAReader` —— 生产 NeoFS REST 路径
  (经 `WithProductionBackend`,需要凭据与独立检索)
- `Neo.Plugins.L2DA.JsonRpcL1DAWriter` —— 提交到 L1 NEP-17 风格合约
- `Neo.Plugins.L2DA.PersistentDAWriter` —— RocksDB 后备本地 store
- `Neo.Plugins.L2DA.CommitteeAttestedDAWriter` —— DAC 委员会多签

### 实操样例:写一个自定义 `ISequencerCommitteeProvider`

如果你的链用非 dBFT 排序器模型(中心化、PoS 轮转、oracle 选定等),实现
`ISequencerCommitteeProvider`,把你的选择逻辑喂给 L2 节点:

```csharp
using Neo.Cryptography.ECC;
using Neo.L2.Sequencer;

public sealed class StakeWeightedSequencerProvider : ISequencerCommitteeProvider
{
    private readonly IStakeOracle _stakes;
    private readonly int _maxSize;

    public uint ChainId { get; }

    public StakeWeightedSequencerProvider(uint chainId, IStakeOracle stakes, int maxSize)
    {
        ChainId = chainId;
        _stakes = stakes;
        _maxSize = maxSize;
    }

    public async ValueTask<IReadOnlyList<CommitteeMember>> GetActiveCommitteeAsync(
        CancellationToken cancellationToken = default)
    {
        // 从你的 stake oracle 拉当前前 N 名质押者。框架不关心你**怎么**选 ——
        // 它只期望一份 CommitteeMember 列表,每个带 PublicKey + L1Address +
        // Status(1=Active)+ ExitsAt。
        var top = await _stakes.GetTopByStakeAsync(_maxSize, cancellationToken);
        return top.Select(s => new CommitteeMember
        {
            PublicKey = s.PublicKey,
            L1Address = s.L1Address,
            Status = 1,                 // Active
            ExitsAtUnixSeconds = 0,     // 活跃成员无退出窗口
        }).ToList();
    }

    public ValueTask<int> GetMaxCommitteeSizeAsync(CancellationToken cancellationToken = default)
        => new ValueTask<int>(_maxSize);

    public ValueTask<bool> IsRegisteredAsync(ECPoint sequencerKey,
        CancellationToken cancellationToken = default)
        => _stakes.HasStakeAsync(sequencerKey, cancellationToken);
}
```

用 provider 计算目标活跃集合，再把公钥交给
`SequencerCommitteeTransactionBuilder.BuildSetValidatorsScript`，由 L2 治理提交。
dBFT 不直接轮询链下 provider，而只读取已经最终确认的原生状态，因此 RPC 暂时
不可用或不同运维者观察事件的时序不同，都不会让共识成员集合产生分歧。NeoHub 的
`SequencerRegistry` 仍是准入来源，确认后的 L2 原生交易是共识激活边界。

### 实操样例:写一个自定义 `IL2Prover` + `IL2ProofVerifier`

Phase 4(ZK 有效性证明)允许运维者带自家证明系统 —— SP1 作为参照出货,但
想要 Halo2、Plonky3 或 Risc0 的链只需实现 prover/verifier 对,并把 verifier
注册到 L1 上的 `NeoHub.VerifierRegistry`。

两个接口都在 `Neo.L2.Abstractions`。这一对必须就同一线协议格式达成一致 ——
prover 在 `ProofResult.Proof` 中输出什么,verifier 之后就解码什么:

```csharp
using Neo.L2;

// Prover 侧:跑在排序器上,产生证明。
public sealed class Halo2Prover : IL2Prover
{
    private readonly IHalo2BackendClient _backend;

    public Halo2Prover(IHalo2BackendClient backend) => _backend = backend;

    public ProofType Kind => ProofType.Zk;  // 与 SP1 共享 ProofType.Zk;链上派发
                                            // 经 VerificationKeyId 区分。

    public async ValueTask<ProofResult> ProveAsync(
        ProofRequest request, CancellationToken cancellationToken = default)
    {
        // 1. 按 VerifierRegistry 期望的规范格式序列化 public input。
        var publicInputBytes = Neo.L2.Batch.BatchSerializer.EncodePublicInputs(
            request.PublicInputs);

        // 2. 把 witness(request.Witness)交给你的证明系统后备。
        var proofBytes = await _backend.ProveAsync(
            publicInputBytes, request.Witness, cancellationToken);

        // 3. 包进规范 RiscVProofPayload 信封。ProofSystem 字节区分 Sp1 / Halo2 /
        //    等,让 verifier 知道用哪个 decoder。
        var payload = new Neo.L2.Proving.RiscVZk.RiscVProofPayload
        {
            ProofSystem = Neo.L2.Proving.RiscVZk.ProofSystem.Halo2,  // 或你注册的 tag
            ProofBytes = proofBytes,
            VerificationKeyId = _backend.VerificationKeyId,
        };

        return new ProofResult
        {
            Proof = payload.Encode(),
            Kind = ProofType.Zk,
            PublicInputHash = Neo.L2.State.StateRootCalculator.HashPublicInputs(
                request.PublicInputs),
        };
    }
}

// Verifier 侧:跑在 L1(链下 pre-flight),并在 VerifierRegistry 注册的、做实际
// 密码学校验的 NeoVM 合约中镜像。
public sealed class Halo2Verifier : IL2ProofVerifier
{
    private readonly UInt256 _expectedVkId;
    private readonly IHalo2BackendClient _backend;

    public Halo2Verifier(UInt256 expectedVkId, IHalo2BackendClient backend)
    {
        _expectedVkId = expectedVkId;
        _backend = backend;
    }

    public ProofType Kind => ProofType.Zk;

    public async ValueTask<ProofVerificationResult> VerifyAsync(
        PublicInputs publicInputs, ReadOnlyMemory<byte> proof,
        CancellationToken cancellationToken = default)
    {
        // 1. 解码规范信封。坏字节 → 带清晰原因失败。
        Neo.L2.Proving.RiscVZk.RiscVProofPayload payload;
        try
        {
            payload = Neo.L2.Proving.RiscVZk.RiscVProofPayload.Decode(proof.Span);
        }
        catch (Exception ex)
        {
            return ProofVerificationResult.Fail($"decode: {ex.Message}");
        }

        // 2. VK pin:调用方期望的 vk 必须与 prover 声明的一致。
        if (!payload.VerificationKeyId.Equals(_expectedVkId))
            return ProofVerificationResult.Fail("vk mismatch");

        // 3. 交给你的 verifier 后备。
        var ok = await _backend.VerifyAsync(
            publicInputs, payload.ProofBytes, cancellationToken);
        return ok ? ProofVerificationResult.Ok : ProofVerificationResult.Fail("halo2 reject");
    }
}
```

Stage-2 ZK 有效性 的参照是 `bridge/neo-zkvm-host/` —— 生产证明守护进程
(`prove-batch daemon --watch <dir>`)。进程内测试用
`Neo.L2.Proving.RiscVZk.MockRiscVProver`(确定性占位)。把 verifier 接到链的启动
序列;经 `NeoHub.VerifierRegistry.RegisterVerifier(proofType, verifierHash)` 注册
匹配的链上 verifier 合约,让规范结算路径拾起它。

---

## 一图看生命周期

```
用户:    ──► 在 L1 上充值(SharedBridge.Deposit)
                                 ↓
L2:      ── L1MessageInbox 出队 → DepositProcessor 铸 L2 GAS
                                 ↓
         用户提交 L2 tx → 排序器排序 → 批处理器累积
                                 ↓
         批次封装 → StateRootGenerator 计算 7 个 root
                                 ↓
         DAWriter 发布批次 payload → DAReceipt → daCommitment
                                 ↓
         证明者产生证明(Multisig / Optimistic / ZK)
                                 ↓
L1:      SettlementManager.SubmitBatchV2(commitmentBytes, l1MessageHash, blockContextHash, forcedInclusionCount)
                                 ↓
         Verifier 派发 → 最终化 → 更新规范状态根
                                 ↓
用户:    提款:SharedBridge.FinalizeWithdrawalWithProof(...)
         (或 L2 卡死时 EmergencyManager.EscapeHatchExitWithProof)
```

每个箭头都是代码库里已有的合约或插件方法。规格映射见 `AGENTS.md` 的
"Mapping doc.md to code" 或 `docs/architecture-walkthrough.md`。

---

## 扩展 vs 分叉

本框架被设计为*扩展*,而非分叉。模式:

- **新链类型**(例如隐私链)→ 在 `CreateChainCommand.cs` 加一个 `--template`
  条目,带正确默认值;其它都复用共享 NeoHub。
- **新证明系统**(例如 Halo2)→ 实现 `IL2Prover` + `IL2ProofVerifier`,经
  `VerifierRegistry` 注册,把 L2 链 config 指向它。
- **新 DA 层**(例如 Celestia、Avail)→ 实现 `IDAWriter`,经 `L2DAPlugin.WithWriter()`
  接上,记录你声明的 `daMode` 字节。
- **新排序器模型**(例如 PoS 轮转)→ 实现 `ISequencerCommitteeProvider`,经
  `L2BridgePlugin` ctor 接上。

每条路径都让链留在 Neo Elastic Network 内部 —— 同一 SharedBridge、同一结算、同一
消息路由 —— 同时让链的*内部*成为运维者所需的样子。

---

## 上 L1:部署 NeoHub

`register-chain` 起作用之前，6 个生产 NeoHub 合约必须部署到目标 L1。默认 deploy bundle 只包含
这 6 个生产合约。`neo-hub-deploy`
工具输出一个 deploy bundle,把每个合约、它的依赖、拓扑排序后解析的哈希都列出:

```bash
# 1. 脚手架一个起步 plan（6 个生产 NeoHub 部署步骤按依赖序，
#    包含 Sp1Groth16Verifier、ZkVerifier、MultisigVerifier、GovernanceController、
#    RollupHub 与 SharedBridge）。
dotnet run --project tools/Neo.Hub.Deploy -- scaffold \
    --output ./my-l2/deploy-plan.json

# 2. 检查 OWNER_REPLACE_ME、GOVERNANCE_COUNCIL_REPLACE_ME 和
#    GOVERNANCE_THRESHOLD_REPLACE_ME，部署时使用真实值。
# 3. 预览部署顺序并打印部署后操作清单。
dotnet run --project tools/Neo.Hub.Deploy -- plan \
    --plan ./my-l2/deploy-plan.json \
    --output ./my-l2/deploy-bundle.json

# 或运行带生产保护的 live testnet deployer。治理必须显式配置 M-of-N：
# 2..64 个互不重复的压缩 secp256r1 key，threshold 至少为 2。
dotnet run --project tools/Neo.Hub.Deploy -- deploy-testnet \
    --rpc https://your-reviewed-n3-rpc.example \
    --expected-network <network-magic> \
    --l2-chain-id 1099 \
    --sp1-program-vkey <32-byte-raw-vkey-or-file> \
    --fraud-replay-domain <32-byte-non-zero-domain> \
    --gateway-program-vkey <32-byte-raw-vkey-or-file> \
    --gateway-replay-domain <32-byte-non-zero-domain> \
    --governance-council <pubkey1,pubkey2,pubkey3> \
    --governance-threshold 2 \
    --emergency-council <separate-account-or-script-hash>
```

实时部署命令要求显式指定治理委员会和门槛，将两者写入报告并从链上读回校验。
批次和 Gateway 程序的验证密钥分别锁定。请提供与 Gateway 主机一致的程序密钥和
重放域。必填参数 `--fraud-replay-domain` 无法启用 Optimistic 挑战窗口。

`plan` 生成的 JSON 预览使用确定性的占位哈希，签名前必须解析真实合约哈希。
部署后操作清单按执行顺序打印在标准输出中。若部署后配置无效，原有文件会保留。
请为 `--plan` 和 `--output` 指定不同的文件。

默认六份合约的清单与实际部署顺序一致，覆盖强制包含费用、RollupHub 和 SharedBridge
的双向绑定、治理目标、批次与 Gateway 验证密钥及多签门槛。锁定注册表之前要核对
两种证明的验证器和密钥。实时命令还会设置单独提供的紧急委员会。

使用已核实的部署报告时，可以在本地演练完整的初始化和注册预览流程。
下面的历史报告仅用作离线示例。操作前请阅读[导入部署报告](#导入部署报告)。

```bash
neo-stack create-chain --chain-id 20260716 --output ./my-l2 --template zk-rollup
neo-stack init-l2 --chain-id 20260716 --output ./my-l2 \
    --from-deploy-report docs/audit/testnet-deployment-20260716-live.json
# 生成 l1.deployed.json、l1.wireproduction-notes.json，并在 Plugins/、node/Plugins/、
# batcher-node/Plugins/ 下安装 L2Settlement、L2Batch、L2Bridge、L2Prover、L2Metrics、L2DA、L2Gateway 配置。
neo-stack bootstrap-genesis --chain-id 20260716 --output ./my-l2
neo-stack register-chain --chain-id 20260716 --output ./my-l2 \
    --from-deploy-report docs/audit/testnet-deployment-20260716-live.json
```

完成 Lean NeoHub 核心支柱（`Sp1Groth16Verifier` → `ZkVerifier` → `MultisigVerifier` → `GovernanceController` →
`RollupHub` → `SharedBridge`）部署与 post-deploy 接线后，把**真实链上**合约哈希与签名
genesis root 传入 `register-chain`（其中 `--message` 可指向统一消息面 `SharedBridge` 哈希，
同时支持 `--rollup-hub` 指定目标 `NeoHub.RollupHub`）：

```bash
neo-stack register-chain --chain-id 1099 --output ./my-l2 \
    --operator <你排序器/多签操作员的真实哈希> \
    --verifier <你 ZkVerifier 部署返回的真实哈希> \
    --bridge <你 SharedBridge 部署返回的真实哈希> \
    --message <你 SharedBridge 部署返回的真实哈希> \
    --rollup-hub <你 RollupHub 部署返回的真实哈希> \
    --genesis-state-root <签名 deployment manifest 中的非零根>
```

这会输出规范 91 字节 `configBytes` 与不可变创世根，让钱包调用 `RollupHub.RegisterChain`
或 `RollupHub.RegisterChainPublic`（由 `GovernanceController.GetAdmissionMode` 把关的
§16.1 流程）。`submit-batch` 则向 `NeoHub.RollupHub` 提交批次（兼容别名 `--settlement-manager`，
无入站消息时允许零值 `--l1-message-hash`）。

---

## 验证你的链已注册

```bash
# Devnet
dotnet run --project tools/Neo.L2.Devnet -- 3 --metrics-port 9090
curl http://127.0.0.1:9090/metrics | grep l2_batch_sealed

# 在 L1 上 register-chain 之后,查 NeoHub.RollupHub:
neo-cli invoke <RollupHubHash> getChainConfig <chainId>
# → 返回 91 字节(按 §16.2 编码的 L2ChainConfig);为空 = 未注册
neo-cli invoke <RollupHubHash> getGenesisStateRoot <chainId>
# → 返回不可变、非零的 batch-1 pre-state trust anchor

# 或查询 5 维 §16.2 安全标签与最新批次高度:
neo-cli invoke <RollupHubHash> getSecurityLevel <chainId>
neo-cli invoke <RollupHubHash> getSequencerModel <chainId>
neo-cli invoke <RollupHubHash> getExitModel <chainId>
neo-cli invoke <RollupHubHash> getDAMode <chainId>
neo-cli invoke <RollupHubHash> getGatewayEnabled <chainId>
neo-cli invoke <RollupHubHash> getPermissionlessExit <chainId>
# L2 RPC 亦提供 O(1) 的 `getlatestbatchnumber`（四语言 SDK 均已封装 getLatestBatchNumber / waitForBatchFinality）
```

一条已注册、产出批次的链发出 `l2.batch.sealed`、`l2.settlement.submitted`、
`l2.proving.generated`、`l2.bridge.deposits`。审计框架
(`Neo.L2.Audit.ChainAuditor`)在跑后跑 6 项不变量检查;devnet 自动跑它们,在
末尾打印 ✅ / ❌。

---

## 证明者部署(Stage 2 ZK 有效性)

如果你的链跑 Stage-2(RISC-V ZK 有效性)模式,证明者应当是与排序器**分开的进
程** —— 这是所有主流 zk-rollup 的架构(Optimism 的 op-batcher/op-proposer
拆分、Arbitrum 的 BoLD provers、ZKsync 的 prover 子系统)。证明者是多 GB、多
CPU/GPU 的工作负载,自己有 SLA;把它耦合进排序器进程脆弱且不可扩展。

框架出货**两种** SP1 集成。挑一个:

### 推荐:进程外 Rust 证明守护进程

**这是生产路径。** 现代 sp1-sdk 6.2.1,依赖图更简单,匹配业界标准 L2 布局。

```bash
# 从仓库根目录构建生产 native executor 与两个证明守护进程:
cargo build --release --locked \
    -p neo-zkvm-guest --bin neo-zkvm-executor \
    -p neo-zkvm-host -p neo-zkvm-gateway-host
# → target/release/neo-zkvm-executor + prove-batch + prove-gateway

# 把 neo-zkvm-executor 的 SHA-256 写入签名 operator release manifest。
# Linux: sha256sum target/release/neo-zkvm-executor
# macOS: shasum -a 256 target/release/neo-zkvm-executor

# 让排序器把封好的批次扔进队列目录(例如 /var/lib/neo-l2/batches/)——
# 每个文件是规范 ProofWitnessArtifactV1,写入 <batch-number>.batch.bin。

# 跑守护进程(通常在 systemd / k8s 下):
prove-batch daemon \
    --watch /var/lib/neo-l2/batches \
    --archive /var/lib/neo-l2/proven \
    --gateway-sidecars /var/lib/neo-l2/gateway-children \
    --poll-secs 5 \
    --max-queue-bytes 17179869184 \
    --max-queue-tasks 64 \
    --prove-timeout-secs 1800

# 仅在启用 Gateway 聚合时运行；.NET Sp1GatewayProofProver 会把规范请求与
# readiness manifest 写入 --queue。
prove-gateway daemon \
    --queue /var/lib/neo-l2/gateway-queue \
    --child-proofs /var/lib/neo-l2/gateway-children \
    --poll-ms 1000
```

batch 守护进程 poll `--watch` 找 `*.batch.bin`,为每个产生真实 ZK 证明,写出
`<name>.proof.bin`(链上提交工件)+ `<name>.proof.vk`(verifying key,按 guest
ELF 稳定)；设置 `--gateway-sidecars` 时还会原子发布规范 compressed child sidecar。
`--watch`、`--archive` 与 sidecar 目录必须位于支持 hard link 的文件系统，且 archive
必须与 watch 在同一文件系统。失败时输入留在原地并大声报警,
让监控捕获 poison-pill 批次。
证明成功后同样保留全部 content-addressed 证据；只有 .NET settlement pipeline 已持久观察
L1 结算并发布匹配的 `*.proof.ack`，daemon 才开始清理。watch/archive 删除与 ack 删除均可在
崩溃后幂等恢复。

`--prove-timeout-secs N` 以墙钟时间为单个证明设上限：daemon 在独立的一次性子进程中证明，
到期即 kill，回收队列槽位并清除任何半成品工件（避免被后续尝试误采纳）。默认值 `0` 保持
进程内证明且无截止时间，因此现有部署在显式开启前行为不变——但在 `0` 下，一次卡死的证明会
无限期阻塞队列。请按最坏批次耗时设置该值。daemon 会在启动日志行报告生效设置
（`proof watchdog: ...`），仅凭日志即可判断队列停滞是有界还是无界。
`neo-stack start-prover` 可在 `--` 分隔符后转发该标志
（`neo-stack start-prover ... -- --prove-timeout-secs 1800`）；该监管入口在分隔符后只接受
`--poll-secs <1..3600>` 与 `--prove-timeout-secs <0..86400>`，其余转发 token 一律拒绝，
因此无法经它覆盖 daemon 的队列与 archive 路径。

Gateway 守护进程只接受 tuple 派生的 sidecar 文件名，使用 commitment 与 sidecar 中
补充的两个 hash、forced count 与 forced queue binding 重建完整 384-byte V2 public inputs，以编译期 batch VK 递归验证全部
compressed proof，最后输出 host 已验证的 356-byte Gateway Groth16，并最后发布 result manifest。
重启时，只有在精确核对 manifest/工件并再次执行终端 Groth16 验证后，完整 result 才能
幂等跳过；没有 marker 时，只清理 regular non-symlink orphan 后重新证明。batch daemon
对 proof/VK/public-values 三件套执行同样的 fail-closed 恢复策略。

proof-bound RPC publisher 查询 `MessageRouter.GetGlobalRoot*` 做 reconciliation，但签名提交
固定调用 `SettlementManager.PublishGatewayGlobalRoot(epoch,references,globalRoot,
constituentRoot,count,backend,proofSystem,vkId,replayDomain,proof)`。`references` 是 1..4096 个
严格排序的 `chainId:uint32 LE || batchNumber:uint64 LE` packed entries。SettlementManager
重新检查当前 finality/Gateway 准入，从 finalized records 重建两棵 roots，推进每链不可回退
watermark，再原子调用 Router。部署后必须 readback MessageRouter 构造参数中的
SettlementManager 绑定与 `SettlementManager.GetMessageRouter`；直接调用 Router 应因 witness
检查失败。此外，`MessageRouter.publishGlobalRoot` 在 `LockGlobalRootGovernance` 执行前会拒绝
第一次发布，因此 `deploy-testnet` 会用 Gateway host 发布时同一组值——proof system
（SP1 = `1`）、aggregation backend（`0xC2` recursive）、verification-key id 与 replay
domain——注册并锁定该 profile。加锁之后更换 profile 只能走 council 批准的
`SetGlobalRootVerifierViaProposal`。

它实际证明的是：排序器先把规范 `NEO4EXEC` 与完整 pre-state `NEO4STW1` 交给
SHA-256 锁定的 `neo-zkvm-executor`。该 native binary 与 SP1 guest 调用同一份
`neo-execution-core` 和 vendored `neo-vm-rs` stateful N4 V1 runtime。C# 在原子提交
状态前校验规范 `NEO4EXR1` 的精确请求 hash、semantic id、roots、gas、effects、完整
post-state 与 public-input hash；随后 SP1 在 zkVM 内重新执行生成的 `NEO4PWIT`。
因此证明绑定 HALT/FAULT、gas、receipt、storage/event effects、post-state、提款/消息根
与结算 public inputs。篡改任一绑定字节都会被 native 校验或 proof verification 拒绝。

主机将 SP1 证明和验证密钥标识打包到规范批次承诺中。
`RollupHub.SubmitAndFinalizeBatchV2` 经 `ZkVerifier` 和已注册的 SP1 验证器
验证后完成最终确认。

### 提交前在链下校验证明

框架出货公开 `verify()`,让运维者付 L1 gas 之前能对证明做健全性检查:

```rust
use neo_zkvm_host;

let proof = std::fs::read("00000042.proof.bin")?;
let vk    = std::fs::read("00000042.proof.vk")?;
let expected_pi_hash: [u8; 32] = /* 来自 BatchExecutionRequest */;

neo_zkvm_host::verify(&proof, &vk, &expected_pi_hash)?;
```

当前电路尺寸下,在强 CPU 上验证约 42 秒。如果你想要双保险,把它折进证明守护
进程的提交前检查里(守护进程默认不跑 —— 证明者已经产出证明,所以验证只能抓
证明者自身的 bug)。

---

## 参考

- 规格:[`doc.md`](../../doc.md)(中文,权威)
- 架构:[`ARCHITECTURE.md`](../../ARCHITECTURE.md)(英文精炼)
- 按组件:[`IMPLEMENTATION_STATUS.md`](../../IMPLEMENTATION_STATUS.md)
- 导览:[`docs/architecture-walkthrough.md`](architecture-walkthrough.md)
- 可观测性:[`docs/telemetry.md`](telemetry.md)
- 持久化:[`docs/persistence.md`](persistence.md)
- 安全模型:[`docs/security-model.md`](security-model.md)
- 规格空白计划:[`docs/spec-gap-plan.md`](spec-gap-plan.md)
