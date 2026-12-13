# neo-n4-sdk

## Batch finality

Use a custom header for all requests from the client and its clones. The request timeout is 30 seconds. The 120-second polling deadline includes requests and delays. An empty chain returns `None`.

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
    if let Some(height) = rpc.get_latest_batch_number().await? {
        if let Some(batch) = rpc.get_batch(height).await? {
            rpc.wait_for_commitment_finality(
                &batch, Duration::from_secs(120), Duration::from_millis(500),
            ).await?;
        }
    }
    Ok(())
}
```

Use `rpc.get_commitment_status(&batch).await?` for one check. Both methods
require a node with `commitmentHash` support. Use `wait_for_batch_finality`
only if any finalized batch at the selected height is acceptable.

<!-- N4-CRATE-VISUAL-GUIDE:START -->
## Technical Visual Guide

These diagrams are local to this crate and explain `neo-n4-sdk` at the technical architecture level. They focus on system role, principles, data movement, workflow, state, proof/evidence, trust boundaries, integration, and runtime lifecycle.

Full technical explanation: [docs/learning-guide.md](docs/learning-guide.md).

| View | Diagram | Mermaid |
| --- | --- | --- |
| System Position | ![System Position](docs/figures/position.svg) | [Mermaid](docs/figures/position.mmd) |
| Technical Principles | ![Technical Principles](docs/figures/principles.svg) | [Mermaid](docs/figures/principles.mmd) |
| Conceptual Architecture | ![Conceptual Architecture](docs/figures/architecture.svg) | [Mermaid](docs/figures/architecture.mmd) |
| Workflow | ![Workflow](docs/figures/workflow.svg) | [Mermaid](docs/figures/workflow.mmd) |
| Data Flow | ![Data Flow](docs/figures/dataflow.svg) | [Mermaid](docs/figures/dataflow.mmd) |
| State Model | ![State Model](docs/figures/state-model.svg) | [Mermaid](docs/figures/state-model.mmd) |
| Proof and Evidence Flow | ![Proof and Evidence Flow](docs/figures/proof-flow.svg) | [Mermaid](docs/figures/proof-flow.mmd) |
| Trust Boundaries | ![Trust Boundaries](docs/figures/trust-boundaries.svg) | [Mermaid](docs/figures/trust-boundaries.mmd) |
| Integration Map | ![Integration Map](docs/figures/integration-map.svg) | [Mermaid](docs/figures/integration-map.mmd) |
| Runtime Lifecycle | ![Runtime Lifecycle](docs/figures/lifecycle.svg) | [Mermaid](docs/figures/lifecycle.mmd) |

### Technical Role

- **Layer:** Developer SDK
- **Purpose:** Rust client SDK for building tools and services that talk to Neo N4 APIs.
- **Inputs:** developer app | gateway endpoint | wallet/config
- **Responsibilities:** Encode API requests | Handle bridge/proof models | Return typed results
- **Outputs:** typed client result | transaction request | query response
- **Consumers:** apps | operators | integration tests

### Reading Order

1. Start with system position and conceptual architecture.
2. Read technical principles, trust boundaries, and state model to understand correctness.
3. Follow workflow and dataflow to see runtime movement.
4. Use proof/evidence flow, integration map, and lifecycle for operational understanding.
<!-- N4-CRATE-VISUAL-GUIDE:END -->
