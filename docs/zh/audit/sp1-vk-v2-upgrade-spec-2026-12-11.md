# SP1 验证密钥 v2 升级规范

[英文原文](../../audit/sp1-vk-v2-upgrade-spec-2026-12-11.md)记录了 2026 年 12 月 11 日拟定的升级流程和次日补充的待办。当前清单固定 SP1 6.2.1。下文描述未来切换步骤，尚未执行链上迁移。

## 必须协调的变更

批次和递归 Gateway 的 guest 可执行文件（ELF）及验证密钥（VK）相互依赖。Gateway 编译时通过 `batch_vk_manifest.rs` 引入批次 VK，所以必须先更新批次，再更新 Gateway。以下改动应在同一次升级中完成。

| 跟踪编号 | 变更范围 |
| --- | --- |
| #1、#2、#6、#7 | 执行核心、批次 guest 与 `external/neo-vm-rs` 的见证解析、脚本边界、确定性计费、系统调用和规范解码 |
| #15、#16、#17、#18 | 递归 guest 的验证、批次计算、哈希和载荷编码 |
| #23、#24 | 固定的 RISC-V 与 no_std 工程依赖锁、清单及结构调整 |

状态转换、收据与执行效果的编码，以及 `crypto-bigint`、`p256`、`hybrid-array` 和过程宏补丁等共享依赖都会影响可复现性。变更前应对齐开发与运行时依赖。

## 构建与核对

在仓库根目录使用装有 Docker、SP1 工具链和 Python 依赖的 Linux 或 WSL2 环境。先核对 384 字节 V2 公共输入，再构建批次 guest。

```bash
python3 scripts/ci/verify_cross_language_encoding.py
cargo test --locked -p neo-execution-core
cd bridge/neo-zkvm-guest
cargo prove build --docker --locked
```

核对产物，在当前目录的 `vk_manifest.rs` 中更新 `PINNED_BATCH_VK_BYTES32` 和 `PINNED_BATCH_ELF_SHA256`。确认递归 guest 引用新批次密钥后继续。

```bash
cd ../neo-zkvm-gateway-guest
cargo prove build --docker --locked
```

核对并更新 Gateway 的 `PINNED_GATEWAY_VK_BYTES32` 和 `PINNED_GATEWAY_ELF_SHA256`。回到仓库根目录，使用 .NET 10 和安装了形式化验证依赖的 Python 环境执行回归。

```bash
cd ../..
dotnet test Neo.L2.sln /p:NuGetAudit=false
python -m unittest discover -s scripts/formal -p "test_*.py"
```

## 链上切换与发布条件

1. 核对 `NeoHub.ZkVerifier` 的批次和 Gateway 锁定状态。若仍可由治理更新，先经 `GovernanceController` 提案、时间锁和执行流程更新两套 VK，再切换证明器。
2. 若已永久锁定，先结清旧部署的在途批次。用 `Neo.Hub.Deploy` 部署经升级的验证目标，注册治理目标，并在接收新批次前锁定两套配置。同步检查 `NeoHub.Sp1Groth16Verifier` 的兼容性。
3. 在 `.github/workflows/build.yml` 手动触发 `sp1-release-gates`，核验 `workspace-release`、`host-real-proof` 和 `gateway-recursive-proof` 三条流程。保留真实批次证明、公共输入不匹配拒绝测试和递归 Groth16 证明的运行证据。
