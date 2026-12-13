# 桥接守恒模型 — 2026-09-18

SharedBridge 每 (chainId, asset) escrow 记账的归纳安全模型。这是手写抽象，**不是**
C#/NeoVM 验证器。模型针对 `Deposit`、`FinalizeWithdrawal*`/`ConsumeAndPayout` 与
`Credit/DebitLockedBalance`（见 `SharedBridgeContract.EscrowAndMessaging.cs`）
的 locked-balance 账本。

## 已建立的性质

- escrow 永不为负：每个可达状态的 `locked >= 0`。
- 守恒成立：`locked == deposited - paid`，因此 payout 永不超过 deposit
  （不会凭空铸造资产，链也不会支付超过其 escrow 的量）。
- `deposit(amount>0)` 转入资产并计 credit；withdraw 在 `currentBal >= amount` 守卫下
  扣减并支付，因此超过 escrow 的取款被拒绝。
- 与 escrow 恰好相等的取款将其清零（合法，非故障）。
- 三个负向对照在移除余额守卫、重放保护或 deposit-credit 对应时构造反例
  （超额支付、双花、凭空 mint）。

## 存款精度

两端精度在 0 到 18 之间，共有 37 种精度差。模型逐一检查是否存在某个整数金额，使
L1 的存款判断与 N4 的精确换算结果不一致。升精度时先缩小上限，降精度时要求余数为零。
参考公式要求铸造量为正、不超过 `2^128`，且与原 L1 金额等值。两个负向对照分别模拟
向下取整和在 L1 单位上套用 L2 上限。

`verify_bridge.py` 执行 53 项检查，其中 5 项为负向对照。原有托管账本模型覆盖所有正数
入账，包含通过新校验的存款。`verify_end_to_end_conservation.py` 的三链聚合模型假定已
精确换算，统一使用 L1 最小单位，避免直接比较精度不同的原始余额。

## 边界与限制

这里的守恒覆盖**L1 escrow 账本**（每链 locked balance = deposits − payouts）。它不证明
L2 mint/burn 或 GAS 供给模型（位于 L2 核心原生合约，属独立义务），也不证明消息哈希、
取款叶 Merkle 绑定或 settlement manager 的 verifyWithdrawalLeaf 路径（由结算模型与
VM 测试覆盖）。重放保护在账本层面建模为 "payout ≤ deposited"；每叶 consumed-key 位
作为防止单叶支付两次的机制被信任，而双花负向对照正说明否则守恒会被破坏。

## 复现

```sh
.venv-formal/bin/python -m unittest discover -s scripts/formal -p 'test_*.py' -v
.venv-formal/bin/python scripts/formal/verify_bridge.py
```

Windows 使用 `.venv-formal/Scripts/python`。五项自测覆盖源码漂移、换行、UNKNOWN、
反例拒绝以及正常模型/负向对照。