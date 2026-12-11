# 第 14 章：异构链与外部桥

除 Neo L1 ↔ Neo L2 的原生共享托管桥（`NeoHub.SharedBridge`）之外，Neo N4 还支持以可插拔验证器架构接入异构外部公链（Ethereum 与其他 EVM 链、Tron、Solana 等）。外链桥在保持统一消息线格式的前提下，允许各外链按阶段从多签 / MPC 验证升级为乐观证明或 ZK 有效性证明，而上层应用无需重写接入逻辑。

## 14.1 架构分层与安全隔离

外链桥与 Neo L1 ↔ L2 核心清算面采用清晰职责分离，同时在合约与密码学边界上遵循严格的不可变性与域隔离原则：

| 组件 | 代码路径 | 职责 |
| --- | --- | --- |
| 外链消息抽象 | `src/Neo.L2.ExternalBridge` | 定义跨外链消息线格式、`ExternalCrossChainMessage`、`ExternalChainId` 命名空间与确定性哈希 |
| SharedBridge 外链路由 | `contracts/NeoHub.SharedBridge` | 在 Neo L1 侧验证外链入站证明、强制源链/目标域及截止时间检查并防止重放 |
| EVM Watchers / Relayers | `watchers/neo-bridge-watcher-eth` | 监听 EVM 链 `NeoExternalBridgeRouter` 的 `Locked` 事件，执行确认深度等待与签名中继 |
| Solana Watchers / Relayers | `watchers/neo-bridge-watcher-solana` | 监听 Solana 侧锁仓事件并生成规范外链跨链证明（支持确定性账户派生与指令解析） |
| 外链侧合约 | `external/foreign-contracts/eth/*.sol`、`external/foreign-contracts/solana/` | 外链端资产托管与路由器；以太坊 Solidity 合约已锁定（不可随意改动） |

> [!NOTE]
> `external/foreign-contracts/eth/*.sol` 中的 Solidity 合约作为外链侧已审计/锚定的路由合约，与 `bridge/neo-execution-core/` 等固定 prover crate 一同保持严格版本锚定，确保外链 ABI 与中继事件布局稳定。

## 14.2 外部链 ID 命名空间

为避免与 Neo L2 `chainId`（从 `1` 开始分配，`0` 保留给 Neo L1）发生域冲突，所有外部公链在协议层使用 `0xE0_00_00_00` 高位前缀保留命名空间：

- **Ethereum Mainnet**：`0xE000_0001`
- **Ethereum Sepolia**：`0xE000_0002`
- **Tron**：`0xE000_0010`
- **Solana**：`0xE000_0020`
- **其他 EVM 链（BSC / Polygon / Arbitrum 等）**：按 16 槽位族对齐表分配（见 [`../external-bridge-evm-chains.md`](../external-bridge-evm-chains.md)）

## 14.3 规范线格式（`102 + N` 字节）

`ExternalCrossChainMessage` 与 Neo 内部 `CrossChainMessage` 保持对称设计，全部多字节整数字段统一采用小端序编码，消息哈希为整段规范字节的双重 SHA-256（`Hash256`）：

| 字段 | 长度 | 说明 |
| --- | ---: | --- |
| `externalChainId` | 4B | 外链标识（`0xE0_xx_xx_xx` 命名空间） |
| `neoChainId` | 4B | Neo 目标域（`0` = Neo L1；非零 = Neo L2 `chainId`） |
| `nonce` | 8B | 每对链、每方向单调递增防重放键 |
| `direction` | 1B | `1` = Neo → 外链，`2` = 外链 → Neo |
| `sender` | 20B | 发送方地址（Neo `UInt160` 或外链截断/规范 20 字节标识） |
| `recipient` | 20B | 接收方地址（20 字节） |
| `deadlineUnixSeconds` | 8B | 过期 Unix 时间戳（`0` 表示无超时限制） |
| `sourceTxRef` | 32B | 源链交易引用（Tx Hash 或签名摘要） |
| `messageType` | 1B | `0` = AssetTransfer，`1` = Call，`2` = AssetAndCall |
| `payloadLength` | 4B | 载荷字节长度（uint32 LE） |
| `payload` | `N` B | 具体转移或调用载荷 |

## 14.4 EVM 链零代码接入与 Watcher 优化

对于所有标准 EVM 兼容链，`NeoExternalBridgeRouter.sol` 在部署时通过构造函数参数注入对应的 `externalChainId`，`watchers/neo-bridge-watcher-eth` 守护进程则完全由配置文件中的 `external_chain_id` 与 RPC 地址驱动：

1. **事件扫描与确认深度**：`EthRpcEventSource` 按配置 `confirmations` 计算安全头（`effective_head`）并仅扫描新增或窗口变更的区块区间，预计算路由器地址与事件 Topic 十六进制字符串以降低热路径分配开销。
2. **本地签名与队列隔离**：由独立的 secp256k1 签名器对规范线格式摘要签名，再通过 `SharedBridge` 验证入站或释放托管资产。
3. **跨链演进路线**：验证层可经治理升级从多签/MPC 演进到 Optimistic 挑战或 ZK 轻客户端验证，而上层线格式保持不变（详见 [`../external-bridge-roadmap.md`](../external-bridge-roadmap.md)）。

## 14.5 参考文档

- [`../external-bridge-roadmap.md`](../external-bridge-roadmap.md) —— 外链桥演进路线与验证器接口设计
- [`../external-bridge-evm-chains.md`](../external-bridge-evm-chains.md) —— 5 步接入新 EVM 链操作手册
- `watchers/neo-bridge-watcher-eth/` —— 以太坊 / EVM Watcher 实现与集成测试
- `watchers/neo-bridge-watcher-solana/` —— Solana Watcher 实现
