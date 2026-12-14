<!-- 本文档为 docs/QUICKSTART.md 的中文版本。 -->

# Neo N4 快速入门指南

**5分钟了解 Neo N4 Layer 2 Rollup**

---

## 🎯 一句话介绍

**Neo N4 是 Neo N3 的超高速 Layer 2，让你的交易快 666 倍、便宜 1000 倍！**

---

## 📊 核心数据

| 指标 | Neo N3 (L1) | Neo N4 (L2) | 提升 |
|------|-------------|-------------|------|
| **速度** | 15 TPS | 10,000+ TPS | **666x** ⚡ |
| **成本** | $0.1/笔 | $0.0001/笔 | **1000x** 💰 |
| **确认** | ~15秒 | ~2秒 | **7.5x** 🚀 |
| **安全** | L1共识 | ZK证明+L1锚定 | **同级** 🔒 |

---

## 🏗️ 三层架构

```
┌─────────────────────────────────────────────┐
│              👥 用户层                      │
│  钱包 │ DApps │ 交易所 │ 开发者            │
└────────────────┬────────────────────────────┘
                 │
┌────────────────▼────────────────────────────┐
│          ⚡ Neo N4 (Layer 2)               │
│                                             │
│  排序器 ──▶ 打包器 ──▶ 证明器 ──▶ 存储     │
│  Sequencer  Batcher   Prover     DA        │
│                                             │
│  • 接收交易  • 打包批次  • ZK证明  • 持久化 │
│  • 2秒确认   • 500-1000笔 • 53秒   • NeoFS │
└────────────────┬────────────────────────────┘
                 │
┌────────────────▼────────────────────────────┐
│          🏦 Neo N3 (Layer 1)               │
│                                             │
│  结算合约 │ 资产桥 │ 治理 │ ZK验证器        │
│  RollupHub SharedBridge Governance Verifier│
│                                             │
│  • 批次验证  • 跨链转账  • 投票  • 最终确认 │
│  • 15秒区块  • GAS/NEO  • 多签  • 10分钟   │
└─────────────────────────────────────────────┘
```

---

## 🔄 交易流程（从提交到确认）

```
1️⃣  用户提交交易
    │
    ▼
2️⃣  Sequencer 排序（2秒内）
    │ ✓ 软确认，可以显示给用户
    ▼
3️⃣  Batcher 打包批次（5-10分钟）
    │ 收集 500-1000 笔交易
    ▼
4️⃣  Prover 生成 ZK 证明（53秒）
    │ 数学证明状态正确性
    ▼
5️⃣  提交到 L1 RollupHub（15秒）
    │ L1 验证证明
    ▼
6️⃣  最终确认（不可逆）✅
    总时间：~10-15分钟
```

---

## 💸 如何在 L1 和 L2 之间转移资产

### 存款（L1 → L2）

```bash
# 在 L1 上锁定 100 GAS
SharedBridge.deposit(100 GAS)
    ↓
等待 L1 确认（15秒）
    ↓
L2 自动铸造 100 L2-GAS
    ↓
资产可用（总时间 ~30秒）
```

### 提款（L2 → L1）

```bash
# 在 L2 上发起提款
L2Bridge.withdraw(100 GAS)
    ↓
等待批次最终确认（10-15分钟）
    ↓
在 L1 上提交 Merkle 证明
    ↓
SharedBridge 解锁资产
    ↓
收到 L1 GAS（总时间 ~15-20分钟）
```

**💡 快速提款（2分钟）：** 通过流动性提供商（需 0.1% 手续费）

---

## 🛠️ 5分钟上手

### 1. 安装工具

```bash
# 克隆仓库
git clone https://github.com/r3e-network/neo-n4.git
cd neo-n4

# 安装依赖
dotnet restore
```

### 2. 启动本地测试网

```bash
# 一键启动（包含 L1 + L2 + 监控）
dotnet run --project tools/Neo.L2.Devnet -- 5

# 等待启动完成（约30秒）
✓ L1 节点启动: http://localhost:10331
✓ L2 节点启动: http://localhost:10332
✓ 监控面板: http://localhost:3000
```

### 3. 发送第一笔交易

```javascript
const { NeoN4Client } = require('@neo-n4/sdk');

const client = new NeoN4Client('http://localhost:10332');

// 发送交易
const tx = await client.sendTransaction({
  from: 'your-private-key',
  to: '0x123...',
  amount: '10',
  asset: 'GAS'
});

console.log(`交易已发送: ${tx.hash}`);
// 输出: 交易已发送: 0xabc123...

// 2秒后软确认
console.log('✓ 软确认');

// 10分钟后最终确认
const receipt = await client.waitForFinality(tx.hash);
console.log('✓ 最终确认');
```

### 4. 部署智能合约

```csharp
// HelloWorld.cs
public class HelloWorld : SmartContract
{
    public static string SayHello(string name)
    {
        return $"Hello, {name} from Neo N4!";
    }
}
```

```bash
# 编译
dotnet build HelloWorld.csproj

# 部署到 L2
neo-stack deploy --contract bin/Release/net8.0/HelloWorld.nef

# 调用
neo-stack invoke --contract 0xABC... --method sayHello --args '["World"]'
# 输出: "Hello, World from Neo N4!"
```

---

## 🔑 关键技术

### 1️⃣ ZK证明（零知识证明）

**是什么？**
数学证明，证明"状态转换是正确的"，但不泄露具体交易细节。

**为什么重要？**
- ✅ L1 只需验证证明（很快）
- ✅ 不需要重放所有交易（节省Gas）
- ✅ 数学确定性（无需挑战期）

**用什么？**
- **SP1** (Succinct Labs)
- **Groth16** 证明系统
- **53秒** 生成时间（500笔交易）

### 2️⃣ 批次打包（Batching）

**原理：**
```
单笔提交 L1: $5 × 500笔 = $2,500
批次提交 L1: $5 ÷ 500笔 = $0.01/笔

节省: 99.6% 💰
```

**权衡：**
- ✅ 成本降低 500-1000 倍
- ⚠️ 最终确认延迟 10-15 分钟
- ✅ 软确认仍然是 2 秒

### 3️⃣ 数据可用性（DA）

**存储在哪？**
| DA层 | 成本 | 速度 | 去中心化 |
|------|------|------|----------|
| **NeoFS** | 低 | 快 | 高 ✅ |
| **Neo L1** | 高 | 中 | 高 |
| **DAC** | 中 | 很快 | 中 |

**默认：** NeoFS（最佳平衡）

### 4️⃣ 形式化验证

**是什么？**
用数学证明代码的正确性。

**覆盖范围：**
- ✅ 23 个模型运行器（19 个 Z3、2 个 CTL、2 个清单对应）
- ✅ 109 个自测（`unittest discover` 必须以 0 退出）
- ✅ 配置、批次、结算、桥接、治理

**示例：**
```python
# 证明：相同的批次字段 => 相同的编码
assert encode(batch1) == encode(batch2) → batch1 == batch2
# Z3 结果: UNSAT（证明成立）✓
```

---

## 💰 经济模型

### 收入来源

```
L2 交易费 = 基础费 + 优先费
           = $0.0001 基础 + $0-0.001 优先
           
日交易量（5,000 TPS）:
  5,000 tx/s × 86,400s = 432M 笔/天
  
日收入:
  432M × $0.0001 = $43,200/天
  
年收入:
  $43,200 × 365 = $15.7M/年 📈
```

### 成本结构

```
月成本:
  • 基础设施: $7,700
  • L1 Gas: $15,000
  • DA 存储: $6,000
  • 运维: $8,000
  ─────────────────
  总计: $36,700/月 = $440k/年

利润:
  $15.7M - $0.44M = $15.3M/年
  
利润率: 97.2% 💎
```

### 盈亏平衡点

```
固定成本: $440k/年 = $1,205/天

盈亏平衡 TPS:
  $1,205 ÷ $0.0001 ÷ 86,400s = 139 TPS

安全边际:
  5,000 TPS ÷ 139 TPS = 36x 🛡️
```

---

## 🔒 安全保障

### 多层防御

```
┌─────────────────────────────────────────┐
│  Layer 1: 多签控制（5-of-7）            │
│  • 紧急暂停                             │
│  • 参数更新                             │
│  • 合约升级                             │
└────────────┬────────────────────────────┘
             │
┌────────────▼────────────────────────────┐
│  Layer 2: 时间锁（72小时）              │
│  • 所有敏感操作延迟执行                 │
│  • 社区有时间审查                       │
│  • 可以紧急否决                         │
└────────────┬────────────────────────────┘
             │
┌────────────▼────────────────────────────┐
│  Layer 3: 形式化验证                    │
│  • 23个数学模型                         │
│  • 自动检测违约                         │
│  • 持续回归测试                         │
└────────────┬────────────────────────────┘
             │
┌────────────▼────────────────────────────┐
│  Layer 4: Bug Bounty（最高$100k）      │
│  • 白帽黑客激励                         │
│  • 外部安全审计                         │
│  • 持续监控                             │
└─────────────────────────────────────────┘
```

### 应急响应

**检测 → 评估 → 遏制 → 根除 → 恢复**

| 严重级别 | 响应时间 | 措施 |
|----------|----------|------|
| **P0（致命）** | 15分钟 | 立即暂停系统 |
| **P1（严重）** | 1小时 | 紧急修复 |
| **P2（重要）** | 4小时 | 计划修复 |
| **P3（一般）** | 24小时 | 常规修复 |

---

## 🎓 学习路径

### 🌱 初级（1-2周）

1. **了解基础概念**
   - 阅读 [NEO_N4_TECH_STACK.md](./NEO_N4_TECH_STACK.md)
   - 观看架构视频（计划中）
   - 浏览 [ARCHITECTURE.md](../ARCHITECTURE.md)

2. **运行本地节点**
   - 启动测试网
   - 发送交易
   - 查看监控面板

3. **开发第一个合约**
   - 编写 HelloWorld
   - 部署到 L2
   - 调用方法

**时间投入：** 每天 1-2 小时

### 🌿 中级（2-4周）

1. **深入理解组件**
   - Sequencer 工作原理
   - 批次打包流程
   - ZK 证明生成

2. **开发 DApp**
   - 前端集成
   - 钱包连接
   - 事件监听

3. **桥接资产**
   - L1 → L2 存款
   - L2 → L1 提款
   - 使用 SharedBridge

**时间投入：** 每天 2-3 小时

### 🌳 高级（4-8周）

1. **运行生产节点**
   - 部署 Sequencer
   - 配置 Prover
   - 设置监控

2. **贡献代码**
   - 修复 Bug
   - 添加功能
   - 编写测试

3. **形式化验证**
   - 学习 Z3
   - 编写证明模型
   - 运行验证

**时间投入：** 每天 3-4 小时

---

## 📞 获取帮助

### 🆘 遇到问题？

**1. 查文档**
- [技术栈详解](./NEO_N4_TECH_STACK.md)
- [运维手册](../docs/operator-runbooks/)
- API文档（未编写；RPC 方法见 `src/Neo.Plugins.L2Rpc/L2RpcServerAdapter.cs`）

**2. 搜索 Issues**
- [GitHub Issues](https://github.com/r3e-network/neo-n4/issues)
- 可能有人遇到相同问题

**3. 问社区**
- Discord: [Neo N4 Community](https://discord.gg/neo-n4)
- Telegram: [@neo_n4_dev](https://t.me/neo_n4_dev)
- 论坛: [forum.neo-n4.network](https://forum.neo-n4.network)

**4. 联系团队**
- 📧 dev@neo-n4.network
- 🐛 报告 Bug（有奖金！）
- 🔒 安全问题: security@neo-n4.network

---

## 🚀 下一步

准备好开始了吗？

### ✅ 开发者
```bash
git clone https://github.com/r3e-network/neo-n4.git
cd neo-n4
dotnet run --project tools/Neo.L2.Devnet -- 5
```

### ✅ 用户
- 下载支持 Neo N4 的钱包
- 从 L1 转移资产到 L2
- 享受快速、便宜的交易！

### ✅ 运营商
- 阅读 [运维手册](../docs/operator-runbooks/)
- 准备硬件（16核+, 32GB RAM+）
- 质押 10,000 GAS 成为 Sequencer

### ✅ 投资者
- 阅读 [经济模型](../ECONOMICS.md)
- 了解 [治理框架](../GOVERNANCE.md)
- 参与 DAO 投票

---

## 🎉 欢迎来到 Neo N4！

**构建未来的高性能区块链应用，从这里开始！** 🚀

---

**文档更新:** 2026年10月1日  
**维护:** Neo N4 Development Team  
**反馈:** docs@neo-n4.network
