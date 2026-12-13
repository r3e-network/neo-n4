# 快速上手

> 从 clone 到本地 devnet 跑通的 5 分钟教程。

## 准备

- .NET 10 SDK（`dotnet --version` ≥ `10.0.0`）。
- [`r3e-network/neo`](https://github.com/r3e-network/neo) Neo core fork 已作为 git
  submodule 引入到 `external/neo`,并跟踪 `r3e/neo-n4-core` 分支（`Directory.Build.props`
  中的 `NeoCorePath` 默认指向该 submodule 路径）。L1 core 工作使用同一 fork 中基于
  上游 `master-n3` 的 `r3e/neo-n3-core`；正常 `neo-n4` 构建不要替换默认 L2
  submodule 指针。请使用 `git clone --recurse-submodules`,或在普通 clone 之后运行
  `git submodule update --init --recursive`。

## 第 1 步 —— 拉取代码并校验工具链

```bash
git clone --recurse-submodules https://github.com/r3e-network/neo-n4
cd neo-n4
dotnet --version            # 期望 10.0.x
ls external/neo/src/Neo     # 确认 r3e-network/neo submodule 已就位
```

如果 clone 时忘了带 `--recurse-submodules`：

```bash
git submodule update --init --recursive
```

## 第 2 步 —— 跑测试

```bash
dotnet test Neo.L2.sln /p:NuGetAudit=false
```

预期:完整的当前 solution 测试清单全部通过。准确用例数由 runner 输出，不把文档
快照当作发布门禁。

如果机器没有外网,`/p:NuGetAudit=false` 会跳过对 nuget.org 的安全审计跳转。

## 第 3 步 —— 跑 devnet 演示

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5
```

应当看到：

```
Neo Elastic Network — devnet runner (chainId=1001, batches=5)
[persist] in-memory stores (devnet default — data lost on restart)

[wire] asset registry: 5 platform mappings (NEO 0→8, GAS/USDT/USDC/BTC fixed decimals; sample GAS L1=0x11111111…1111 → L2=0xf684fdbd…ee28)
[wire] route = Optimistic (sequencer-signed attestation over the canonical public inputs)
[wire] keyed state store + oracle (0 initial entries)
[wire] sequencer committee: 3 active members
[wire] DA writer = NeoFsLikeDAWriter (mode=NeoFS)
[wire] tx executor = ReferenceTransactionExecutor (no-op smoke-test default — pass --executor riscv for NeoVM2/RISC-V, --executor counter for the sample custom-executor demo, or --executor neovm for legacy NeoVM compatibility)
[wire] in-memory metrics (l2. canonical naming)

────── batch #1 ──────
  [deposit] minted 1000000 → Alice (nonce=1) via SharedBridgeDepositRecord
  [withdraw] staged 10000 from Alice → Bob (nonce=1)
  [DA]   layer=NeoFS commitment=0xc7a1cb54…7819b6
  [seal] preRoot=0x00000000…000000 postRoot=0xb27e9548…51d165 verify=True
[…]
✅ devnet run complete.
```

刚才发生了什么：

- **3 个排序器**注册进委员会（`RollupHub` 排序器集合的内存后备）。
- **5 个批次**依次跑过 `ReferenceBatchExecutor`,每个批次包含一笔充值 + 一笔提款。
- **5 个平台资产映射**已经注册:NEO 是 0→8,GAS 是 8→8,USDT/USDC 是 6→6,
  BTC 是 8→8。这套目录资产的 L2 asset id 内置在 r3e N4 core fork 里,
  因此 L1↔L2 和 L2↔L2 路由使用同一套 symbol 与 decimal 策略。
- **`KeyedStateStore`** 存放真实的 (asset, holder) → 余额映射；每个批次的
  `preStateRoot` 等于上一个批次的 `postStateRoot`(状态根连续性得到保证)。
- 每个批次将其负载发布给 **DA writer**,产生的承诺被绑入证明的 public inputs。
- 默认由 **Optimistic** 路径的排序器对规范公共输入签名，`OptimisticVerifier` 负责核验。
  侧链模板使用 3/4 多签，ZK 模板只演示模拟证明。
- **Alice 的净余额**在结尾与预期总和进行对账。

### 持久化 devnet（重启后状态保留）

加上 `--data-dir <path>` 把所有 store 切到 RocksDB：

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5 --data-dir /tmp/neo-l2-devnet1
# 以只读方式核验所有批次和当前状态
dotnet run --project tools/Neo.L2.Devnet -- 0 --data-dir /tmp/neo-l2-devnet1
# [persist] verified batch 5, last block 5, root ...

# 追加第 6、7 批
dotnet run --project tools/Neo.L2.Devnet -- 2 --data-dir /tmp/neo-l2-devnet1
#   alice balance:    27720000 (expected 27720000)
```

首次运行请选择新目录。PowerShell 用户可将示例中的路径统一替换为 `"$env:TEMP\neo-l2-devnet1"`。
重启时沿用原来的 `--config` 和 `--executor`。核验前请停止写入。批次数为 0 时必须指定
`--data-dir`。程序在内存中重放 Reference 和 Counter 演示，逐批核对承诺。
NeoVM 和 RISC-V 演示只核对固定 `RET` 交易及其预期结果，无需启动虚拟机。
运行结束时，RPC 摘要会显示已核验的最新提款叶哈希。旧目录、证明缺失及中断处理见[恢复说明](./persistence.md)。

### 核对链配置

编辑后执行 `neo-stack validate <path>/chain.config.json`。运行 `init-l2`、`register-chain`、
`start-*` 和指定目录的 `deploy-bridge-adapter` 时，使用与文件一致的非零 `chainId`。
同一 JSON 对象中的键必须唯一。Devnet 预览允许省略可选标签，显式标签必须是大小写匹配的单个枚举名称。
字段有误时，命令会在打开存储前报错。在 Windows 上，`init-l2` 接受带或不带 BOM 的 UTF-8 节点配置文件，复制时保留原始字节。

`[configured preview] getsecuritylabel` 显示链配置预览。紧接着的 `devnet DA` 行显示本次运行
实际使用的 DA 模式、回执类型和存储介质。指定 `--data-dir` 时使用本地 RocksDB。
省略该参数时数据保存在内存中，除非显式选择 Local，否则使用 NeoFS 模拟器。
Devnet 不会向外部 DA 网络发布数据。

## 第 4 步 —— 生成 NeoHub 部署 bundle

```bash
dotnet run --project tools/Neo.Hub.Deploy -- scaffold \
    --output deploy-plan.json
dotnet run --project tools/Neo.Hub.Deploy -- plan \
    --plan deploy-plan.json --output bundle.json
```

`bundle.json` 是一份拓扑排序、依赖已解析的 4-Pillar Lean NeoHub 合约部署调用序列
（`Sp1Groth16Verifier`、`ZkVerifier`、`GovernanceController`、`RollupHub`、`SharedBridge`
以及可选的 `MultisigVerifier`）——每个 `$step:<name>` 占位符都替换成了确定性的 stub 哈希。
生产部署会把 bundle 喂给一个带钱包的执行器，让它对每一步签名并广播。

`plan` 命令还会打印 bundle 自身无法完成的接线动作，例如：

```
Required post-deploy actions:
  - RollupHub.SetGovernanceController(GovernanceController)
      # enable §16.1 admission & governance policy
  - SharedBridge.SetSettlementManager(RollupHub)
      # bind L1 escrow settlement hub
  - RollupHub.SetSharedBridge(SharedBridge)
      # enable atomic L1<->L2 bridge commitments
  - ZkVerifier.RegisterVerificationKey(...)
      # register pinned SP1 program vkey & verifier bindings
```

## 第 5 步 —— 构建一个智能合约

```bash
dotnet build contracts/NeoHub.RollupHub/NeoHub.RollupHub.csproj /p:NuGetAudit=false
nccs contracts/NeoHub.RollupHub/NeoHub.RollupHub.csproj \
    --output contracts/NeoHub.RollupHub/bin/sc
```

`dotnet build` 负责 C# 合约类型检查。`nccs` 显式产出部署工具和 CI 使用的
`.nef` 与 `.manifest.json` 工件。保持两步显式执行,本地演练才会和生产流水线一致。

## 接下来去哪儿

- **`ARCHITECTURE.md`** —— 主规格(`doc.md`)的英文精炼版。
- **`docs/architecture-walkthrough.md`** —— 把 `doc.md` 各节映射到代码的叙事导览。
- **`IMPLEMENTATION_STATUS.md`** —— 按阶段的覆盖矩阵 + 范围外清单。
- **`AGENTS.md`** —— 给 AI 协作贡献者的指南。
- **`CONTRIBUTING.md`** —— 代码风格、命名约定、PR checklist。
- **源码 XML 文档** —— 每个公开类型都指向 `doc.md` 的某个小节；IDE 提示框就是导航。

## 排错

**构建失败,出现 `NU1900` / nuget audit 报错。**
在构建命令上加 `/p:NuGetAudit=false`。仓库的 `Directory.Build.props` 已经设置了
`NuGetAudit=false`,但少数 restore 路径会重新求值该属性。

**`dotnet test` 报 `Could not find external/neo/src/Neo/Neo.csproj`。**
r3e-network/neo submodule 没初始化。在仓库根目录跑
`git submodule update --init --recursive`,或者重新带
`git clone --recurse-submodules` clone。如要指向另一处 checkout,可在命令行覆盖:
`dotnet build /p:NeoCorePath=/path/to/neo/src`。

**合约不输出 `.nef` 文件。**
在合约类型检查后显式运行 `nccs <contract.csproj> --output <contract>/bin/sc`。
如果本机没有 `nccs`,从 `r3e-network/neo-devpack-dotnet` 安装,或执行
`dotnet tool install -g Neo.Compiler.CSharp`。

**想要真正的 ZK 证明(Stage-2 有效性)?**
构建 Rust 证明守护进程:`CPATH=~/.local/include cargo build --release -p neo-zkvm-host`
(需要 SP1 工具链 —— 通过 `sp1up` 安装)。然后以
`target/release/prove-batch daemon --watch <queue-dir>` 启动；.NET 排序器把封好的批次扔
进队列目录,守护进程吐出对应的 `*.proof.bin` + `*.proof.vk` 用于 L1 提交。详见
`docs/launching-an-l2.md` 的 "Prover deployment" 一节。
