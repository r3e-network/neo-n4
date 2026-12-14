# 跨组件管道活性模型 — 2026-09-18（v2：2026-12-14）

排序器批处理管道的 CTL 时态逻辑组合模型：反审查强制入列 FIFO 队列**组合**批次结算
生命周期，用 pyModelChecking 模型检查器在乘积 Kripke 结构上校验。这将单组件 outbox
活性模型扩展到**跨组件组合**切片。

## 组合

状态为 `(队列深度 ∈ {0,1,2}, 阶段 ∈ {idle, sealed, proving, proved, submitted,
confirmed}, 携带数 ∈ {0,1,2})`——18 个状态。收集态持有队列深度且不携带任何交易；
在途态已将队列排空进批次，并记录该批次携带多少强制交易。转移：收集阶段用户入列强制
交易；封装批次把整个队列排空进批次（全排空纪律）；批次随后证明（带重试自环）、提交、
确认，epoch 完成回到收集。终局确认会核销所携带的交易，它们由此离开系统。Kripke 结构
是全的（每个状态都有后继）。

## 已建立的跨组件性质

- **管道可完全排空**：`AG EF(confirmed ∧ 队列空)`——从每个可达状态都存在到完全排空
  （批次确认、队列空）的路径。
- **队列经由批次排空**：`AG(队列非空 → ¬E[¬sealed U (队列空 ∧ ¬sealed)])`——排队的强制
  交易只被批次取用消耗，绝不会被静默丢弃。
- **无死锁陷阱**：`AG EF(sealed ∨ confirmed)`。
- `AG(idle → EF(sealed))` 与 `AG(submitted → EF(confirmed))`——每个阶段都会推进。
- **回滚精确恢复批次所携带的交易**（v2）：`AG(携带=1 ∧ 在途 → EX(idle ∧ 队列=1))`
  以及携带为 2 的对应式——治理回滚绝不丢弃强制交易；自测
  `test_rollback_cannot_invent_queue_depth` 钉住它也绝不会恢复出超过被回滚批次所携带
  的数量。
- **重启后的节点仍可排空**（v2）：`AG(idle ∧ 队列非空 → EF(confirmed ∧ 队列空))`。

五个负向对照翻转：去掉封装消耗边后，队列满的死锁（排队交易永远无法被消耗）可达；
去掉提交边后，Confirmed 从整个管道不可达；静默丢弃边让排队交易无需经过 sealed 即可
消失；回滚若丢弃所携带的交易，则两条恢复义务同时被破坏。

`verify_pipeline_liveness.py` 共 13 项义务（8 项跨组件活性/回滚、5 项负向对照），全部
通过。`pipeline-liveness-result.json` 记录工具、范围和信任假设。六项自测验证全部义务、
恢复性质的承重性、恢复上限、初始状态集合、源码漂移与工具可导入。

## v2 变更：回滚与重启恢复（2026-12-14）

`REVIEWED_SOURCE_SHA256` 由 `1ba37e98…` 更新为 `2855d8db…`，同时**扩展了模型**，而不是
只刷新摘要。`InMemoryForcedInclusionSource` 变为 `IRevertibleForcedInclusionSource`：
它把每条入列条目归档到 `FIQA`，在构造器中从 `FIRQ` 记录恢复被回滚条目，并通过
`RestoreRevertedTransactions` 重新打开它们。v1 的 Kripke 结构无法表达其中任何一项：

- 没有回滚边，被回滚批次所携带的强制交易不可观测；
- 它把封装建模为队列消耗，而实现是**只读排空**——条目直到 L1 终局由 `MarkConsumed`
  才移除，因此在途批次才是这些交易的持有者，队列为空；
- 它把初始状态固定为空队列，而重启后恢复到 `FIRQ` 条目的节点起点非空。

重新证明了什么：五项 v1 义务在扩展结构上依然成立，并新增上述三项义务。恢复义务经过
承重性检验而非空转——移除回滚边或让它恢复 0 时 `holds` 翻转为 `False`，且 18 个状态
全部可达。

一处如实说明：把每个收集深度都作为初始状态，在此处**并未改变任何证明结果**，因为 18 个
状态从空队列本就全部可达。它的作用是显式声明重启假设，而不是扩大覆盖面。

## 诚实范围

本模型覆盖**双组件排序器管道组合**（队列 × 批次生命周期）。它不建模完整多组件网络
组合（Gateway 联邦、多链路由）、网络时间活性、SP1 证明活性或拜占庭故障场景。队列
有界为深度 2（有界模型检查；无界 FIFO 不变量在 forced-inclusion-model.md 中单独证明）；
封装排空全部排队交易（全排空纪律；FIFO 模型覆盖部分消耗）。重试失败折叠进 proving
自环。回滚建模为对所携带交易的一次原子恢复；`ForcedQueueChanges` 的原子性与
`FIRQ`/`FIQA` 记录编码由单元测试覆盖，不由本模型覆盖。

## 复现

```sh
.venv-formal/bin/python -m unittest discover -s scripts/formal -p 'test_*.py' -v
.venv-formal/bin/python scripts/formal/verify_pipeline_liveness.py
```

Windows 使用 `.venv-formal/Scripts/python`。需要 `pyModelChecking==1.3.4`。
