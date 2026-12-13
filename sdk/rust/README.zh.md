# neo-n4-sdk

## 批次最终确认

以下示例为客户端及其克隆设置自定义请求头。单次请求超时为 30 秒，等待最终确认的 120 秒总时限包含请求与轮询间隔。空链返回 `None`。

```rust
use neo_n4_sdk::{L2RpcClient, Result};
use reqwest::header::{HeaderMap, HeaderValue};
use std::time::Duration;

async fn check_latest() -> Result<()> {
    let mut headers = HeaderMap::new();
    headers.insert("x-client", HeaderValue::from_static("indexer"));
    let rpc = L2RpcClient::with_headers(
        "http://node.example:30332", 1099, Duration::from_secs(30), headers,
    )?;
    if let Some(batch) = rpc.get_latest_batch_number().await? {
        rpc.wait_for_batch_finality(batch, Duration::from_secs(120), Duration::from_millis(500)).await?;
    }
    Ok(())
}
```

<!-- N4-CRATE-VISUAL-GUIDE-ZH:START -->
## 技术可视化指南

这些图都放在本 crate 目录下，用技术架构视角解释 `neo-n4-sdk`。重点是系统位置、技术原理、数据移动、工作流、状态、证明/证据、信任边界、集成关系和运行生命周期。

完整技术解释见 [docs/learning-guide.zh.md](docs/learning-guide.zh.md)。

| 视图 | 图 | Mermaid |
| --- | --- | --- |
| 系统位置图 | ![系统位置图](docs/figures/position.zh.svg) | [Mermaid](docs/figures/position.zh.mmd) |
| 技术原理图 | ![技术原理图](docs/figures/principles.zh.svg) | [Mermaid](docs/figures/principles.zh.mmd) |
| 概念架构图 | ![概念架构图](docs/figures/architecture.zh.svg) | [Mermaid](docs/figures/architecture.zh.mmd) |
| 工作流图 | ![工作流图](docs/figures/workflow.zh.svg) | [Mermaid](docs/figures/workflow.zh.mmd) |
| 数据流图 | ![数据流图](docs/figures/dataflow.zh.svg) | [Mermaid](docs/figures/dataflow.zh.mmd) |
| 状态模型图 | ![状态模型图](docs/figures/state-model.zh.svg) | [Mermaid](docs/figures/state-model.zh.mmd) |
| 证明与证据流图 | ![证明与证据流图](docs/figures/proof-flow.zh.svg) | [Mermaid](docs/figures/proof-flow.zh.mmd) |
| 信任边界图 | ![信任边界图](docs/figures/trust-boundaries.zh.svg) | [Mermaid](docs/figures/trust-boundaries.zh.mmd) |
| 集成关系图 | ![集成关系图](docs/figures/integration-map.zh.svg) | [Mermaid](docs/figures/integration-map.zh.mmd) |
| 运行生命周期图 | ![运行生命周期图](docs/figures/lifecycle.zh.svg) | [Mermaid](docs/figures/lifecycle.zh.mmd) |

### 技术角色

- **层级:** 开发者 SDK
- **目的:** 用于构建访问 Neo N4 API 的工具和服务的 Rust SDK。
- **输入:** 开发者应用 | 网关端点 | 钱包/配置
- **职责:** 编码 API 请求 | 处理桥/证明模型 | 返回强类型结果
- **输出:** 强类型客户端结果 | 交易请求 | 查询响应
- **消费方:** 应用 | 运维工具 | 集成测试

### 阅读顺序

1. 先看系统位置图和概念架构图。
2. 再看技术原理图、信任边界图和状态模型图，理解为什么这样设计是正确的。
3. 然后看工作流图和数据流图，理解运行时如何移动。
4. 最后看证明/证据流、集成关系和生命周期，理解系统如何进入真实运行。
<!-- N4-CRATE-VISUAL-GUIDE-ZH:END -->
