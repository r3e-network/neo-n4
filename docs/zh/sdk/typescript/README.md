# 中文版本：@neo-n4/sdk

> 对应英文文档：[sdk/typescript/README.md](../../../../sdk/typescript/README.md)
> 维护规则：英文文档发生结构、命令、路径、接口、合约数量、测试证据或安全结论变更时，本中文版本必须同步更新。

## 安装与测试

在 Windows PowerShell 或 WSL2 中进入 `sdk/typescript`，使用与锁文件兼容的 Node.js 和 npm。

```bash
npm install
npm run build
npm test
```

## 等待批次最终确认

批次号使用 `bigint`。最高批次可能尚未最终确认，空链会返回 `null`。以下示例将轮询间隔设为 500 毫秒。调用方的取消信号可在 60 秒后提前终止等待。

```ts
import { L2RpcClient } from "@neo-n4/sdk";

const client = new L2RpcClient({ endpoint: "http://node.example:30332", chainId: 1099 });
const latest = await client.getLatestBatchNumber();
const selected = latest === null ? null : await client.getBatch(latest);
if (selected !== null) {
  const final = await client.waitForCommitmentFinality(selected, {
    timeoutMs: 120_000,
    pollIntervalMs: 500,
    signal: AbortSignal.timeout(60_000),
  });
  console.log(final.statusName);
}
```

此示例需要 Web Crypto 和支持 `commitmentHash` 的节点。单次核对可调用 `getCommitmentStatus(selected)`。
若接受同一高度的替代批次，可按高度调用 `waitForBatchFinality(latest)`。

取消和超时会抛出 `L2RpcTransportError`。已回滚批次或无效响应会抛出 `L2RpcProtocolError`。服务端错误保留错误码，链 ID 不匹配时应先核对节点地址和配置。

## 维护检查清单

- 英文源文件新增章节时，在这里补充对应中文章节或中文摘要。
- 英文源文件新增图表、SVG、Mermaid、流程图或架构图时，必须在 docs/zh/figures/ 下补齐同名中文图表。
- 英文源文件新增命令时，中文版本必须保留可复制命令，并说明 Windows / WSL2 前提。
- 英文源文件新增安全结论时，中文版本必须保留风险等级、影响范围、修复状态和验证证据。
- 英文源文件新增外部依赖或链上前提时，中文版本必须保留相同前提，不能把未验证的公网部署写成已完成。

## 同步状态

本文件已作为 sdk/typescript/README.md 的中文对应版本纳入仓库级本地化覆盖检查。后续修改由单元测试强制要求中文 counterpart 继续存在。