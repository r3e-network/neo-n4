# 中文版本：SDKs

> 对应英文文档：[sdk/README.md](../../../sdk/README.md)
> 维护规则：英文文档发生结构、命令、路径、接口、合约数量、测试证据或安全结论变更时，本中文版本必须同步更新。

## 本页用途

这是 Neo Elastic Network L2 RPC SDK 总览。中文版本用于解释各语言客户端、
安装入口、API 面和与 `Neo.Plugins.L2Rpc` 的关系。

## 中文摘要

- 对应文件：sdk/README.md。
- 当前 SDK 覆盖 C#/.NET、TypeScript、Rust、Python 四种类型化绑定，以及一个零构建静态 Web Explorer。
- 四种类型化 SDK 都遵循同一形状：构造函数接收 `(endpoint, chainId)`，响应内出现 chainId 时必须交叉校验。
- 四种类型化 SDK 都覆盖 `doc.md` §14.1 的 10 个 RPC 方法：批次、批次状态、状态根、提款证明、消息证明、L1 deposit 状态、资产映射、安全等级和完整安全标签。
- 错误分类保持一致：`Transport`、`Protocol`、`Server`、`MismatchedChainId`。其中 `MismatchedChainId` 表示链 ID 与客户端配置不一致，既可能来自服务端响应，也可能来自传给承诺方法的批次。
- Python SDK 位于 `sdk/python/`，使用标准库实现，测试命令为 `PYTHONPATH=sdk/python python3 -m unittest discover -s sdk/python/tests`。

四种 SDK 都会将 `getl2batch` 返回的链 ID、批次号、区块范围、九个哈希、证明类型、证明长度和内容与 `encoded` 承诺字节核对。不匹配时返回协议错误。响应内部一致不能证明执行正确性或最终性。

[网页浏览器](web-explorer/README.md)内置 TypeScript 客户端，部署仅需一个 HTML 文件。可查询批次和存款、验证提款包含关系并检查状态根连续性。

## 最新批次与最终确认

扩展方法 `getlatestbatchnumber` 返回最高的已封装批次号，字段 `latestBatchNumber` 使用十进制字符串。空链必须显式返回 `null`，缺失字段属于协议错误。旧节点可能返回 `-32601`。已封装批次仍可能待确认，无批次参数的 `getl2stateroot` 只返回最新已最终确认的状态根。

`getl2batchstatus` 的状态码 0 到 4 依次对应 `Unknown`、`Pending`、`Challengeable`、`Finalized` 和 `Reverted`。四种 SDK 在节点省略 `statusName` 时自动补全。若节点返回该字段，值必须与状态码对应的名称完全一致。未知状态码、空值和名称冲突都会触发协议错误，轮询也会停止。

治理回滚后，内置 RPC 存储对已发布又撤销的批次返回 `Reverted`，直到同一高度发布替代批次。
在此期间查询批次和指定高度的状态根都返回 `null`。等待终局时一旦读到 `Reverted` 就会停止。
若两次轮询之间已完成替换，应在使用终局结果前核对批次承诺。旧版本已删除且没有撤销标记的高度仍返回 `Unknown`。

| SDK | 查询最高批次号 | 按高度等待终局 |
| --- | --- | --- |
| C# | `GetLatestBatchNumberAsync` | `WaitForBatchFinalityAsync` |
| TypeScript | `getLatestBatchNumber` | `waitForBatchFinality` |
| Python | `get_latest_batch_number` | `wait_for_batch_finality` |
| Rust | `get_latest_batch_number` | `wait_for_batch_finality` |

轮询在最终确认、回滚、超时或 RPC 错误时结束。总时限包含请求和轮询间隔。Python 同步传输可能延迟返回，客户端会丢弃超时后到达的成功响应。节点已经答复的错误（例如承诺哈希不一致）保留其原因，不会变成超时。

### 核对指定批次

上表中的等待方法只跟踪高度。若业务依赖特定批次，请保存首次通过 `getl2batch` 获取的批次对象，
确认非空后传给下列方法（Rust 传引用）。例如 TypeScript 可用 `await client.waitForCommitmentFinality(batch)`。

| SDK | 单次核对 | 等待指定承诺终局 |
| --- | --- | --- |
| C# | `GetCommitmentStatusAsync` | `WaitForCommitmentFinalityAsync` |
| TypeScript | `getCommitmentStatus` | `waitForCommitmentFinality` |
| Python | `get_commitment_status` | `wait_for_commitment_finality` |
| Rust | `get_commitment_status` | `wait_for_commitment_finality` |

这些方法调用 `getl2batchstatus(chainId, batchNumber, true)`，在同一次响应中核对状态和包含证明的完整承诺哈希。
同高度替换、旧节点缺少 `commitmentHash` 都会报错。请使用支持此查询的节点，TypeScript 环境需提供 Web Crypto。
`Unknown` 和 `Reverted` 均须返回显式空哈希，前者继续等待，后者终止。查询只反映当前节点的报告，提款前仍需核对 L1 结算。

传入其他链的批次时，四种 SDK 都在发送请求前抛出 `MismatchedChainId`，并携带客户端和批次各自的链 ID。

## 共享场景校验

[四语言一致性脚本](../../../scripts/ci/run_sdk_conformance.py) 在运行前核对 12 个按承诺等待终局的共享场景。
原始哈希和仅改变证明后的哈希均从完整批次计算。脚本还检查状态顺序、JSON 类型、显式空值和错误预期。
报告中的 `scenarioCounts.offlineCommitmentFinalityCases` 按共享场景计数，各语言可以将多个场景合并到一个测试中。
向量还固定 `getlatestbatchnumber` 扩展的两个用例：空链，以及大于 `2^53` 的批次号。
样本缺失或无效时脚本会生成失败报告并跳过语言测试。运行前后文件哈希不一致时，整组检查失败。

## 维护检查清单

- 英文源文件新增章节时，在这里补充对应中文章节或中文摘要。
- 英文源文件新增图表、SVG、Mermaid、流程图或架构图时，必须在 docs/zh/figures/ 下补齐同名中文图表。
- 英文源文件新增命令时，中文版本必须保留可复制命令，并说明 Windows / WSL2 前提。
- 英文源文件新增安全结论时，中文版本必须保留风险等级、影响范围、修复状态和验证证据。
- 英文源文件新增外部依赖或链上前提时，中文版本必须保留相同前提，不能把未验证的公网部署写成已完成。

## 同步状态

本文件已作为 sdk/README.md 的中文对应版本纳入仓库级本地化覆盖检查。后续修改由单元测试强制要求中文 counterpart 继续存在。
