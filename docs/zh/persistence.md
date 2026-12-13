# 持久化

Neo Elastic Network 的 L2 组件通过 `Neo.L2.Persistence` 抽象来持久化关键状态。
**生产部署一律用 RocksDB**;内存版本只用于测试和 devnet。

## 为什么这件事重要

L2 状态并非铁板一块。一部分状态在重启时可以从 L1 重新派生(asset registry、批次
元数据)—— 丢了只是慢一点重启,不算 bug。但另一部分状态一旦丢失就会破坏安全或正
确性不变量:

| 状态                                  | 丢了会出什么事                                                       |
| ------------------------------------- | -------------------------------------------------------------------- |
| 已最终化的消息 包含证明         | 节点重启后 RPC 客户端查不到证明;桥停摆。                            |
| 提款 包含证明                   | 用户无法在 L1 领取已最终化的提款。                                   |
| 强制纳入的已用 nonce 集合             | L2 可能重新执行或拒绝某笔强制 tx —— 破坏 at-most-once。              |
| 确定性 state-store 内容               | 重启后的 post-state 根 ≠ 重启前的 pre-state 根;承诺产生分歧。       |
| DA blob 字节(L2 自己持有时)         | 验证者无法重建被声明过的内容。                                       |
| 排序器委员会 + 退出窗口               | 半途的退出 deadline 丢失;作恶排序器被重新接受或卡死。              |

每多一个 RocksDB 后备 store,就少一个由重启引发的事故来源。

## 抽象

`IL2KeyValueStore`(在 `Neo.L2.Persistence`)是每个可持久化组件都委托过去的、最小
的、字节键-字节值的 store 接口:

```csharp
public interface IL2KeyValueStore : IDisposable
{
    void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value);
    bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value);
    bool CompareExchange(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedValue,
        ReadOnlySpan<byte> newValue);
    byte[]? Get(ReadOnlySpan<byte> key);
    bool Delete(ReadOnlySpan<byte> key);
    bool Contains(ReadOnlySpan<byte> key);
    IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix);
    long Count { get; }
}

public interface IAtomicL2KeyValueStore : IL2KeyValueStore
{
    bool CompareExchangeBatch(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations);
    void ReplaceAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> entries);
    bool CompareExchangeAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> expectedEntries,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> replacementEntries);
}
```

仓库自带两种实现:

| 类                          | 适用场景         | 后备                              | 重启留存 |
| --------------------------- | --------------- | --------------------------------- | -------- |
| `InMemoryKeyValueStore`     | 测试、devnet    | `SortedDictionary<byte[], byte[]>` | 否       |
| `RocksDbKeyValueStore`      | 生产            | RocksDB 11.8.1.4423(Snappy 压缩)       | 是       |

重启耐久性是显式能力，不依赖类名约定：`RocksDbKeyValueStore` 实现
`IDurableL2KeyValueStore`，内存后备不实现。`KeyValueProofWitnessStore.IsDurable` 继续传递
该能力。生产 settlement 接线会在创建任何 RPC/进程资源前拒绝易失的 proof-witness store
或 forced-inclusion event store；测试和自定义 devnet 仍可使用通用 `Wire` 路径。

两个内置后备都实现 `IAtomicL2KeyValueStore`。`CompareExchangeBatch` 会先验证所有条件要求
的 key 确实不存在或逐字节相等，再把全部 put/delete 作为一个线性化提交执行。RocksDB 使用
一次同步、带 WAL 的 `WriteBatch`；因此返回成功就是持久恢复边界，而不只是内存观察结果。

一套共用的 `KeyValueStoreContractTests` 同时作用于两种后备 —— 行为完全一致;未来要加
LevelDB / SQLite / 云端后备,只需新加一个 TestClass + `Create()` 工厂方法。

## 各组件接线

目前有 7 个组件把关键持久化状态委托给 `IL2KeyValueStore`。每个组件都有一个使用内存
后备的默认 ctor(适合测试)和一个接受调用方提供 store 的备用 ctor:

### 1. DA writer(`Neo.Plugins.L2DA.PersistentDAWriter`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/da");
plugin.WithWriter(new PersistentDAWriter(rocks, DAMode.NeoFS, ownsStore: true));
```

或者更简单 —— 在插件配置段里设置 `DataDirectory`,`L2DAPlugin` 会自动在该路径打开
RocksDB:

```json
{
  "PluginConfiguration": {
    "DAMode": 1,
    "DataDirectory": "/var/lib/neo-l2/da"
  }
}
```

### 2. State oracle(`Neo.L2.Executor.State.KeyedStateStore`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/state");
var store = new KeyedStateStore(rocks);
var oracle = new KeyedStateRootOracle(store);
```

相同数据在内存和 RocksDB 中的 `ComputeRoot()` 结果一致。`KeyedStateStore` 流式处理两个内置后端的有序快照，
对自定义后端的数据单独排序，并兼容超过见证尺寸限制的历史条目。
`MerkleStatePostStateRootOracle` 和 SP1 状态见证路径仍执行尺寸限制，只扫描一次有序快照。键必须按无符号字节序严格递增。出现重复或降序键时，扫描会报错。
无序输入可使用 `KeyedStateMerkleTree.ComputeRoot`，它会在需要时对副本排序。

有序扫描只需保留前一个键和每层一个待合并的哈希。生成单键证明时还会保存路径上的兄弟哈希。
这里的内存开销只指树计算，存储层仍可能创建快照或复制数据。叶子编码、奇数节点复制规则和证明字节格式保持不变。

内置 Neo 批次执行器搭配真实状态根计算器时，执行器、收件箱和根计算器必须使用同一原子存储。
应为完整前状态快照和内存工作副本预留空间。两个内置后端对未改变的键值共享不可变字节，各快照使用独立索引。
暂存区在计算最终状态根前冻结。RocksDB 在获取写锁前生成有序差异，在锁内核验完整快照，即使没有变更也要核验。
有变更时通过一次同步批量写入提交。

交易暂存层将待提交的修改和底层有序记录按键合并。前缀、范围和反向查询返回独立快照，
调用方修改查询结果不会改变底层数据或暂存内容。范围查询含起点、不含终点。反向查询含起点键，
不含以起点键为前缀的更长键。边界留空表示该端不设限。

提交时，所有暂存过的键都必须与原值或原来的缺失状态一致，即使最终没有净变更。
冲突处理和非原子后端的限制见[执行器规范](src/Neo.L2.Executor/SPEC.md#交易暂存与提交)。

### 3. 消息 router 已最终化证明(`Neo.L2.Messaging.InMemoryMessageRouter`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/messages");
var router = new InMemoryMessageRouter(
    inbox: null, outbox: null,
    finalized: rocks, ownsFinalized: true);
```

收件箱和发件箱在重启后重新构建。终局消息证明保存在独立的键值库中。

内置的两种消息路由器都实现了 `IAtomicMessageProofSink`。ZK 结算宿主在批次终局后提供完整的 L2→L1 消息证明集。
路由器核对链、批次号、叶子位置和完整消息根，沿用消息哈希作为键，一次提交全部证明。
重放已验证工件可以补齐旧版本逐条写入留下的缺项。任一证明冲突都会中止整批写入，重试前应核对已存证明及其来源工件。

单条证明使用一次条件插入。多条证明和回滚需要支持 `IAtomicL2KeyValueStore` 的后端。
回滚会核对读取时缺失的键，并发补发造成冲突时应按当前状态重试。路由器与 RPC 数据库分别提交。
仅实现 `IFinalizedMessageProofSink` 的第三方接收方继续逐条接收证明。

### 4. RPC store 证明(`Neo.Plugins.L2Rpc.InMemoryL2RpcStore`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/rpc-proofs");
var store = new InMemoryL2RpcStore(
    chainId: 1001,
    level: SecurityLevel.Optimistic,
    proofs: rocks,
    ownsProofs: true);
```

提款证明、消息证明、批次记录、充值状态与资产映射共享同一个 RocksDB（通过 1 字节
前缀区分），节点重启时经由 `RehydrateFromProofStore()` 自动全量还原，与 L1 数据源共同保持可恢复性。

见证工件和执行状态均落盘后，结算服务会更新 `getl1depositstatus(0, nonce)`。
消费状态表示存款已进入对应 L2 批次，L1 终局性仍需通过 `getl2batchstatus` 查询。
同 nonce 的 Call 不影响存款。离线启动先验证本地完整批次链并恢复执行状态，再补齐索引。

ZK 宿主把此存储注册为证明接收方后，结算流程调用 `IAtomicFinalizedOutputSink.PublishFinalizedOutputsAsync`。
存储先核对批次号、叶子顺序和两棵完整的 Merkle 树，再在同一条件事务写入终局批次、消息证明、提款证明并清除旧撤销标记。
任一记录冲突时整个事务都不会写入。可重放持久化工件来补齐缺失证明，完全相同的重试也要核对持久化批次和撤销标记。

RPC 保留 L1 记录的原始证明。即便同一次执行的本地证明字节不同，也要保留原清单用于重试和审计。
DA 恢复若读到零长度的证明且缺少本地清单，会在本地补生成证明。发布时仍保留原字段长度和承诺哈希。
运行中会比对最近已对账高度的完整承诺。重启后核对见证库摘要以及 RPC 索引提供的终局摘要。
旧库若两种摘要都缺失，首次与执行字段匹配的 L1 终局承诺将成为比对基准。本地证明无法单独还原当时 L1 接纳的字节。

如果旧索引保存了不同的证明，结算会停止。请将 `getl2batchstatus(chainId, height, true)`
返回的摘要与包含证明的完整 L1 承诺规范编码的 Hash256 比较。先排查治理回滚，再备份共享数据库，
在独立存储中从已验证的检查点恢复索引。切换前核对充值、资产映射和两类证明。
不要原地改写终局记录或清除共享数据库中的其他数据。

此路径要求 `IAtomicL2KeyValueStore`，两种内置后端均支持。单条补发会核对已有批次的终局状态和对应根。
没有批次记录和撤销标记的独立证明库仍可接收已验证证明。
`RecordMessageProof` 和 `RecordWithdrawalProof` 没有高度信息，仅供受信任的原始数据导入。
事务范围仅限 RPC 数据库。消息路由器有独立存储，所有接收方成功后才确认归档。仅注册批次的接收方仍只接收终局承诺。

治理回滚期间，见证库同时保存检查点（`PWRB`）和后续批次按顺序排列的内容哈希（`PWRD`）。
服务核对隔离分支后，在一个 RPC 存储事务中移除相关批次、存款归属和匹配的消息及提款证明。
消息路由器也会在清除检查点前撤销自己的证明副本。
每个已发布后被移除的批次都会在同一事务内写入 `Reverted` 标记。键前缀为 `0x06`，
高度后缀沿用批次索引的大端顺序。值包含 4 字节小端链 ID 和被移除记录（含状态字节）的 Hash256，
用来核对替代批次对应的记录版本。`0x03` 下的批次记录编码不变。发布替代批次时，同一事务清除标记。
回滚和替换需使用支持原子写入的后端。不要与忽略标记的旧版写入方混用。同高度同时存在批次与标记时启动失败。

未发布的高度和旧版本已删除且没有标记的高度仍返回 `Unknown`。无关的待处理存款和资产映射保持不变。
证明原文冲突时恢复会停止，检查点仍保留。根据已验证工件恢复匹配的证明后，可重启重试。
旧版检查点缺少后续批次列表时，各高度只有一个候选工件才允许从隔离归档恢复。

### 5. 强制纳入的已用 nonce 集合(`Neo.L2.ForcedInclusion.InMemoryForcedInclusionSource`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/forced-inclusion");
var src = new InMemoryForcedInclusionSource(
    chainId: 1001,
    consumed: rocks,
    ownsConsumed: true);
```

使用持久化存储的本地队列会恢复已消费标记和因回滚重新入队的交易。重启后需要重新提供普通待处理交易。
生产环境的 `RpcForcedInclusionEventScanner` 在推进区块游标前，先记录每条已最终化的 L1 入队事件的序号。
`RpcForcedInclusionSource` 在登记初始序号前核对扫描器的链 ID 和 RollupHub 合约哈希，
再从存储重建索引。扫描失败的区块会在下次扫描时重放。

读取时按序号分段，每段至多 256 条，直到取得所需数量的待处理交易或到达末尾。
已消费的条目可能使读取跨越更多分段。任何一段读取失败，都不会提交此前各段观察到的消费结果。
只缓存了队列前部时，较小的请求可以复用缓存，超出范围的请求会重新读取。
`HasOverdueCachedEntry` 返回 false 不能排除后续条目已逾期。旧版 `getEntry` 仅能兼容条目读取。
RPC 来源在删除跟踪记录前，必须确认 `isConsumed` 为真，且 `getNextForcedNonce` 返回的队首
大于该序号。普通查询、逾期检查和显式确认都遵守这一规则，哪怕所有序号都显示已消费。
每次尝试跨页读取时共用一次队首核对。没有跟踪序号时不查询队首。

封批时还要检查非空缓存，待处理序号必须从当前队首开始连续排列。队首已前进时重读一次。
已跟踪的未消费条目缺失时，封批和全量逾期检查会报错。迁移时手动提供的序号可能不连续，
普通查询在没有观察到消费时可以返回可见条目，这类不完整的结果不会进入缓存。
若同时出现未消费条目缺失和已消费序号，则读取失败，所有跟踪记录保留以便重试。

内置来源返回的交易字节、哈希和发送者均为独立副本。批次生成器在查询预留记录前保存自定义来源的结果。
若枚举数量与声明不符，请修正来源后重试同一区块。

L1 确认消费后，结算插件先调用 `AcknowledgeFinalizedAsync`，再将证明清单标为完成。
本地队列核对归档交易并写入已消费标记。RPC 队列清除旧缓存，在下次读取时核对链上消费状态，
确认后才移除对应序号。自定义来源应允许重复确认，以便在清单写入中断后重试。

治理回滚会恢复 RollupHub 的强制交易队首。批次生成器会核对撤销分支的序号是否重复，
以及是否仍被保留分支占用。接入的强制交易来源需要实现 `IRevertibleForcedInclusionSource`。
受影响的交易全部恢复后，结算插件才会清除回滚检查点。

RPC 扫描器持久化恢复的序号和原交易哈希，保留原 L1 游标。恢复过程支持离线重启。
下次读取队列时会从 L1 获取原始条目。未消费的条目缺失或哈希不符时暂停封批。
回滚前开始的消费查询无法删除刚恢复的序号。

内置内存和 RocksDB 存储将每次恢复或确认的变更整批写入。扫描器在删除跟踪记录前核对原值，
防止持有旧标记的实例删除后来恢复的交易哈希。比对失败时，先从当前存储重新加载扫描器，再重试。
未实现 `IAtomicL2KeyValueStore` 的自定义存储应只使用一个写入者，写入中断后可能需要重放。

本地来源使用 `FIQA` 归档原始条目，使用 `FIRQ` 记录重新入队的交易。每条链使用独立的存储目录，
并将归档与已消费标记一同保留。旧版标记没有原始发送者和期限，缺失归档时会停止恢复，
直到原始队列数据可用。

### 6. 排序器委员会成员(`Neo.L2.Sequencer.InMemorySequencerCommitteeProvider`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/sequencer");
using var p = new InMemorySequencerCommitteeProvider(
    chainId: 1001,
    store: rocks,
    ownsStore: true);
```

内存字典保持热路径;所有写入(Register / BeginExit / Finalize)都影子写入 KV store。
构造时,成员被从 store 还原到字典里 —— 重启可以从上次进程停下的位置接着跑,**包括
半途的退出窗口**。没有持久化时,半途退出中的节点重启可能丢失 `ExitsAtUnixSeconds`
deadline,要么把本应进入冷却的排序器重新接受,要么拒绝完成一个窗口已过的退出。

### 7. 证明见证与 settlement 恢复（`Neo.L2.Persistence.KeyValueProofWitnessStore`）

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/proof-witness");
using var witnesses = new KeyValueProofWitnessStore(rocks, ownsStore: true);
```

该库保存不可变的证明见证记录、证明清单、重试状态和回滚检查点。回滚时将被撤销的批次尾部
及其证明隔离。中断后可以从同一个检查点恢复。完成回滚时删除待处理标记和后继清单，
归档见证仍然保留。

改变执行状态前，管线从创世根开始连续核对保留分支和归档分支，检查批次号、区块范围、
执行配置、状态根、消息槽位和强制交易队列顺序。后继见证缺失或状态根不匹配时保留回滚检查点。
若接入批处理器，还会先确认涉及的消息源和队列具备恢复能力。

内存库与 RocksDB 先修复有序索引，再读取回滚版本。在同一写锁下核对版本并清除 `PWRB` 与
`PWRD`。共享的 `PW` 前缀下有其他写入时，当前恢复可能失效。待写入结束后使用原库重试，
已完成的回调需要支持幂等重放。若持续失败，参见[事件响应手册](INCIDENT_RESPONSE.md)。

内置原子见证库在发布输出前，将 `PWFC | artifactContentHash` 与 `PWRF` 终局标记一起提交。
值为完整 L1 承诺规范编码的 32 字节 Hash256。备份和恢复时应一并保留。原有清单和对账高度编码保持不变，
首次核验通过的对账可补齐旧终局清单的摘要。仅实现生命周期更新的旧适配器仍依赖独立 RPC 摘要跨重启核对证明。

回滚隔离被撤销的工件时，同一事务移除相应清单及其活跃摘要。重新提交同一执行工件可使用不同的证明。
内存库与 RocksDB 在发布期间核对规范历史版本，并在推进 `PWWK` 的写入操作内再次核对。
其他写入方改变历史后，须重新对账。已执行的接收方要能处理相同内容的重放。

有序批次索引（`PWI2`）指向规范见证（`PWIT`）。重试或迁移旧库时，原子存储仅在见证内容
仍与首次读取一致时补建缺失的索引。若回滚已移除见证，迁移会跳过它，过期的重复提交会失败。
隔离批次时，检查点计算、原子写入条件和归档都使用同一份见证字节。

见证库打开后首次按序读取时，即使迁移标记（`PWIM`）存在，也会核对规范见证与有序索引的键。
内置后端在核对时只复制见证键。发现缺项后，先解码对应见证，核对链 ID 和批次号，
再以原始字节仍然相同为条件补写索引。回滚隔离前也会执行该检查。同一实例追加批次时
会更新已核对的版本，其他实例写入、发生回滚或整库恢复后会重新核对。

若索引指向不存在的见证、索引值非空或迁移标记损坏，恢复会停止。应保留原库，与已验证的
检查点核对后再恢复。已有索引对应的见证丢失时，不能用新提交覆盖。取消历史查询会停止范围
扫描，下一次查询会继续未完成的修复。

首次查询强制交易预留序号时，见证库按序读取规范批次。内置内存和 RocksDB 后端为最近查询的链
保留不可变的有序序号集合。集合包含已终局的条目，避免滞后的 L1 响应导致重复纳入。
成功追加批次时增量更新集合。单独更新证明清单不会使其失效。

后端在内存中跟踪见证和索引的变化。回滚、其他实例提交或整库恢复后，下次查询会重新检查
库中的迁移标记并重建集合。扫描期间记录发生变化时，最多尝试八轮，仍不稳定就报错，避免返回
部分结果。取消迁移后可从已完成的条目继续，标记损坏时需检查见证库。未提供变更跟踪的自定义后端
每次查询都会读取历史。本次改动不增加持久化键或链上编码字段。

宿主可在封批前调用 `ProcessReadyDeposits` 准备铸币指令。它跳过本地已处理的存款，
把预留交给封批器。选中的存款必须来自 L1（链号 0）、指向本链、使用正 nonce，
且符合规范哈希。校验或金额换算失败时，修正记录或映射后即可整批重试。
`DepositProcessor.ConsumedCount` 统计该实例已生成指令的存款数，不能用于确认铸币已执行。

连续小批量处理时，内置来源会跳过同一处理器已处理的连续前缀。较小编号迟到、释放预留或
回滚恢复时，起点会相应前移到较小的编号。切换处理器后按各自的处理记录选取。
只实现 `ISharedBridgeDepositSource` 的自定义来源仍通过逐步扩大查看范围来查找新存款。

队列稳定时，`ScanAndProcessReadyDepositsAsync` 扫描已终局事件，只补读本次准备新指令所需的记录。
已经生成指令的存款在封批时仍可能需要读取 `getDeposit`。要预热全部未预留记录，可调用
`ScanSharedBridgeDepositsAsync`。两种宿主扫描均可发现其他扫描器新增的编号。
内置存储在编号索引的版本没有变化时复用已加载的索引，未提供版本跟踪的存储重新加载。

RPC 来源在队列锁内核对本批所选的全部记录，再进行预留。并发确认导致较小编号进入本批时，
会补读缺少的记录并重新检查。连续 8 次无法取得完整记录时，本次请求失败且不会新增预留，
待队列稳定后可重试。

本地处理器按存款来源或提款发送人分组，每组每 64 个连续编号共用一个位图字，
只为出现过的编号段分配空间。编号稀疏或发送人增多时，内存占用会增加。
重建处理器会清空这些标记，原生桥合约负责持久化存款消费状态。
资产映射查询结果、封批后的提款记录、根和证明均为独立快照。

封批时，存款来源与消息路由器先扫描已达到终局性的事件，再分别按 nonce 从小到大预留。
扫描器先持久化所有匹配的 nonce，再推进游标。队列稳定时，封批名额限制的是合约记录读取量，
区块发现和 nonce 持久化仍按完整扫描范围执行。

- `ScanAndDrainAsync` 首次使用时加载存款索引，只补读本批名额内缺少的存款记录。
  主动调用存款来源的 `ScanAsync` 可刷新持久化索引并预热全部未预留记录。
- 每个 `RpcMessageRouter` 最多同时读取 8 条 `getL1ToL2Message` 记录。所选消息全部
  通过校验后才一起预留。读取期间队列变化会使本次选择失效，可能需要重读。部分读取失败后，
  在缓存过期或队列变化前，重试可复用已通过校验的完整分组。
- 记录缺失、格式错误或超出存储上限时，本次领取会停止。请核对链 ID、SharedBridge 地址
  和 RPC 错误中的 nonce，待节点可正常提供记录后重试。当前名额以外的异常记录不会阻塞本批。

RPC 存款来源为最近 100,000 个已确认的 nonce 保留缓存条目，有消息哈希时一并保存。
更早的 nonce 在内存位图中保留消费标记，旧游标重扫时不会重新领取。回滚只清除对应的位，
并重新持久化这些 nonce。位图随已消费编号范围增长，重启时从已提交的工件重建。
`SoftConsumedCount` 只反映近期缓存大小。

收件箱和存款队列在查看、预留时返回独立快照。请保留原始消息用于确认或释放。
调用方复用载荷缓冲区不会改变队列内部的记录、回滚恢复的内容或已确认的哈希。
事件扫描器保留生成游标键时的合约地址，切换桥合约部署时需使用对应的扫描器。

离线启动时，结算插件一次遍历即可恢复批次检查点和所需的 L1 消息历史。插件从创世状态开始
核对批次编号、区块范围与状态根。恢复收件箱时，插件会在提交执行状态或标记消息已消费前
拒绝重复的消息槽位。存款与普通调用可以使用相同的 nonce。若上次回滚中断，还可能需要
单独核对保留分支。启动成本仍随历史长度增长。

本地运营状态与健康查询从同一份恢复状态中取得待处理批次数。检查点探针不提交执行状态，
也不代为完成回滚。回滚期间检查点暂不可用。内置存储可在见证和索引版本不变时复用经过
完整核验的检查点，版本变化后会重新遍历。没有版本跟踪的存储每次查询均读取历史。
显式调用 `GetLatestDurableCheckpointAsync` 时，若能取得对账锁，仍会核对历史并恢复
执行状态。对账锁忙时，该方法采用与探针相同的读取路径。

启用的结算插件在本地恢复后开始对账，有新批次时立即唤醒。空闲时，上轮结束 15 秒后再检查。
全链已完成对账时，插件只核对最后一个已对账高度。内置 RPC 客户端在一次只读 `invokescript`
调用中读取状态与承诺，响应格式异常时立即停止。旧客户端在查询承诺前后分别读取状态。
若两次状态不同，本轮检查停止。该兼容路径无法识别两次读取间发生且状态相同的替换。
状态倒退或承诺不符会阻止提交。
若 L1 报告 `Reverted`，插件会先核对保留分支和规范状态根，再隔离撤销分支。
状态根不符时保留本地分支，等待下一轮核对。

提交交易仍在等待确认、链上尚无批次记录时，插件继续轮询。若链上已存在承诺匹配的
`Pending` 状态 ZK 或多签批次，生产对账会发送一笔可能产生额外 L1 费用的终局化交易。
交易执行时检查状态，复用链上原始承诺。本地保留原提交交易哈希和证明清单，回读快照后才确认终局或处理回滚。
持续失败会计入已有重试上限并阻止后续批次提交。未提供 `ISettlementPendingBatchFinalizer` 的
自定义客户端继续轮询。检查点读取与 DA 恢复不会发送这笔交易。

替代批次被接受之前，RollupHub 仍可能显示旧批次的 `Reverted` 状态。存储通过高度索引
（`PWQH`）查找隔离工件（`PWQA`）。旧归档缺少索引时，首次查询可用匹配的工件补建索引。
结算插件在广播替代批次前检查起始状态根，交易待确认时不会重复提交。已被观察或确认的替代批次
若再次被撤销，插件会重新执行恢复流程。同一工件的不同提交清单均保存在 `PWQP` 中。

结算插件会核对保留分支与已撤销分支是否重复消费同一个消息槽位，遇到冲突就停止恢复。
存款和普通调用各自使用独立的 nonce 空间。内置来源实现了 `IRevertibleL1MessageSource`，
RPC 扫描器重新登记受影响的 nonce，保留原 L1 区块游标。接入自定义来源时，若有消息需要
恢复而来源不支持此操作，检查点会保留以便重试。

批次生成器释放未完成批次中的预留消息，按保留分支恢复批次编号、预期区块高度和前置状态根。
如果提交区块期间分支发生变化，`ProcessCommittedBlock` 可能抛出 `RevertedBatchException`。
宿主应从异常的 `NextExpectedBlock` 指定的高度开始重放本地账本。Neo 的区块提交处理器
会在下一块提交时补读缺失的区块。恢复会核对保留的历史批次，所需时间随历史长度增长。

| 操作 | 恢复行为 |
| --- | --- |
| 批处理插件启动时调用 `RestoreBatcherAsync` | 在本地完成待处理的回滚，核验批次连续性，修复最后一次状态提交并恢复 L1 消息消费记录。此路径无需 L1。 |
| `GetLatestDurableCheckpointAsync` | 显式本地恢复取得对账锁后执行相同的历史校验。结算期间的并发探测使用缓存或只读检查点。 |
| `GetLatestCheckpointAsync` | 核对 L1 已记录的承诺、对应的证明清单、连续终局批次及规范状态根，再更新结算标记和发布结果。L1 已有记录但本地缺少证明清单时，启动会停止。 |
| `RecoverFromDaAsync` | 中断后使用同一份已认证的 DA 回执重试。复用相符的批次记录，恢复执行状态和缺失的证明清单，保留已有证明与已提交的交易 ID。回执或承诺冲突、L1 状态回退时停止恢复。 |

L1 没有记录的批次交给后续对账完成证明与提交。Pending 和 Challengeable 只能标记为已观察。
确认终局并回读持久化的证明清单后才发布结果。发布失败时可重试同一批次，接收端接受相同的证明。
只有发布成功后才通知证明服务清理工件。

## 运维配置范例

一个生产 L2 节点通常划出一个总目录,给每个 store 一个子目录:

```
/var/lib/neo-l2/
├── da/                  # PersistentDAWriter
├── state/               # KeyedStateStore
├── messages/            # InMemoryMessageRouter(已最终化证明)
├── rpc-proofs/          # InMemoryL2RpcStore(提款 + 消息)
├── forced-inclusion/    # InMemoryForcedInclusionSource(已消耗)
├── sequencer/           # InMemorySequencerCommitteeProvider(成员 + 退出窗口)
└── proof-witness/       # KeyValueProofWitnessStore(artifact、proof、finality + 回滚)
```

每个 RocksDB 实例都是独立的 —— **不是**同一数据库的 column family。这是有意为之:
一个数据库损坏不会拖垮其它的,运维者也可以单独备份/恢复。

## Devnet 运行器

指定 `--data-dir` 后，进程内 devnet 会把数据保存在本地，方便下次续跑。首次运行请选择新目录。
核验、备份或恢复前请先停止写入，确保各个独立数据库对应同一个时间点。

```bash
# 首次运行 —— 写入 RocksDB
dotnet run --project tools/Neo.L2.Devnet -- 5 --data-dir /tmp/devnet1

# 以只读方式核验所有批次和当前状态
dotnet run --project tools/Neo.L2.Devnet -- 0 --data-dir /tmp/devnet1
# [persist] verified batch 5, last block 5, root ...

# 追加第 6、7 批
dotnet run --project tools/Neo.L2.Devnet -- 2 --data-dir /tmp/devnet1
#   alice balance:    27720000 (expected 27720000)
```

批次数为 0 时必须指定 `--data-dir`。程序以只读方式打开全部数据库，使用已保存的执行器信息。
核验和续跑都会从第 1 批开始，逐批检查证明、区块范围、状态根衔接、本地 DA 原文和存款索引，
再核对当前状态根与 Alice 的余额。程序在独立内存状态中重放 Reference 和 Counter 演示。
对 NeoVM 和 RISC-V，程序核对固定的单笔 `RET` 交易、零 Gas 回执、空执行效果和桥接余额变化，
无需启动虚拟机。交易根、回执根、提款根、两类消息根和执行后状态根都必须与批次一致。
核验耗时随批次数线性增长。

每个演示批次在处理收件箱时销毁一次 GAS。如果交易还产生提款，程序会在发布 DA 前停止。
本地终局后，程序保存提款包含证明，并通过 `getl2withdrawalproof` 核对最新一笔。
查询参数为链号和输出中的完整提款叶哈希。本地证明不会触发 L1 付款。

只读核验会报告缺失的提款证明。正数续跑先核验历史和当前状态，再补回缺失证明。
存在孤立、冲突或提前发布的证明时，程序会停止恢复。旧版零发起合约记录只允许出现在
历史开头，且必须与当时的演示提款完全一致。这类记录无法发布为领取证明。

程序在 `rpc-proofs/` 中记录执行器、链 ID、证明类型和实际生效的安全标签。重启时请沿用原来的设置。
可以移动配置文件或调整 JSON 排版。更换执行器或标签时请用新目录。省略 `--data-dir` 时只能运行正数批次，
数据仅保存在内存中。

旧目录没有上述记录时，请指定原来的配置和执行器。程序核对历史交易和证明后，在正数批次的续跑中
补记当前设置。只读核验不会补写记录。旧批次无法还原当时没有保存的标签。NeoVM 与 RISC-V 演示使用
相同的 RET 交易，旧版 NeoVM 目录必须恢复 `neovm-state/`，旧版 RISC-V 目录请显式指定 `--executor riscv`。

请一起备份和恢复 `state/`、`rpc-proofs/`、`sequencer/`、`da/`。使用 `--executor neovm` 时还需保留
`neovm-state/`。内置 RET 交易不会改写原生存储，因此程序会核对原生状态是否与完整的创世状态一致。
持久化演示使用本地 DA（`DAMode.Local`），RPC 安全标签仍展示配置声明的 DA 模式。

若末批为 `Pending`，核验模式会返回非零退出码。使用正批次数续跑时，程序按以下方式恢复。

- 状态尚未提交时，重新执行这一批并核对已有承诺。这一批计入本次批次数。
- 状态已经提交时，先补齐存款索引并确认该批，再追加指定批次。存款只入账一次。
- 必要目录缺失、状态根不匹配或 DA 内容不一致时，停止续跑。请恢复同一时间点的完整备份，或换用新目录开始演示。

## 运维 checklist

- [ ] 每个需要持久的 L2 组件都用 `(IL2KeyValueStore)` ctor 重载。空参默认 ctor 仅
      用于测试 —— 不要发布。
- [ ] 传给 `RocksDbKeyValueStore` 的目录在持久化存储上(不是 `tmpfs` 或临时容器卷)。
- [ ] 备份覆盖上述 7 个子目录。只备份其中之一可能让 L2 在恢复时进入不一致状态(例
      如:已消耗 nonce 在,但对应的最终化证明丢失)。
- [ ] 跑 L2 节点的进程对每个目录都有写权限。
- [ ] 停机时释放所有迭代器和数据库实例。关闭 RocksDB 实例后，新的操作会被拒绝，已经开始的扫描
      仍可读完原快照。最后一个迭代器释放时才会关闭原生句柄。重新打开同一目录前，请先完成或释放全部扫描。

## 添加新持久化后备

要加(比如)LevelDB 或 DynamoDB 这类云端 KV:

1. 实现 `IL2KeyValueStore`。
2. 给 `tests/Neo.L2.Persistence.UnitTests/UT_KeyValueStore.cs` 加一个 TestClass,
   继承自 `KeyValueStoreContractTests`,提供指向你的后备的 `Create()` 工厂方法。
   共享合约测试照原样跑。
3. 在相应插件的 `WithWriter` / ctor 注入点接上。

消费者侧无需改动 —— 抽象让它们与后备无关。

## 备份与恢复

**备份或恢复前停止所有使用该数据库的进程，核验完成后再恢复服务。** CLI 不会代为停机。
一次 checkpoint 只覆盖一个 RocksDB 库。要备份整条链，请在所有写入停止后记录最终化批次与状态根，
并协调保存各持久化库、创世清单、审阅过的配置和相关证明工件。

### 选择数据库

使用 `--database-dir` 指定实际库目录。常见的链目录相对路径包括 `data/state`、
`data/settlement/proof-witness` 和 `data/settlement/da`。操作前以宿主实际配置为准。
数据库名为 `rocksdb` 时也可使用原有父目录参数。每次调用只选一种路径形式。

| 命令 | 精确路径 | 等效的父目录参数 |
| --- | --- | --- |
| `rocksdb-backup` | `--database-dir /srv/node/rocksdb` | `--node-data-dir /srv/node` |
| `rocksdb-restore` | `--database-dir /srv/node/rocksdb` | `--target-dir /srv/node` |

归档应存放在源库和目标库之外。建议每个库使用独立的备份目录。

### 创建备份

```bash
neo-stack rocksdb-backup \
  --database-dir /var/lib/neo-l2/data/state \
  --backup-dir /mnt/backups/state \
  --retention-days 30
```

源库必须已有 `CURRENT` 和 `MANIFEST-*`。命令创建原生 checkpoint，以只读方式重新打开，
校验表文件并扫描所有条目。读取出错时立即停止。文件系统允许时可对不可变表文件使用硬链接。

命令发布唯一命名的 ZIP、包含 64 位十六进制摘要的 `<archive>.zip.sha256` 文件和最新的
`manifest.json`。请另行保存命令打印的摘要。每个文件单独通过重命名发布，若最新清单更新失败，
请核对输出的归档和摘要路径后再重试。`--retention-days` 仅记录保留策略，不自动删除旧归档。
核验替代备份后再按策略清理旧 ZIP 及对应的摘要文件。

### 从备份恢复

建议先恢复到独立目录。将下面的变量设为实际归档路径和备份时独立保存的可信摘要。

```bash
neo-stack rocksdb-restore \
  --snapshot-file "$STATE_ARCHIVE" \
  --expected-sha256 "$STATE_SHA256" \
  --database-dir /srv/recovered/data/state
```

1. 相邻的 `.sha256` 文件和显式指定的 `--expected-sha256` 均须与 ZIP 一致。两者都缺失时，
   命令会提示并按旧归档处理。与 ZIP 同处保存的摘要可发现意外损坏，无法证明来源。
2. 在目标卷暂存解压结果。归档根目录和 `rocksdb/` 中必须恰有一个 checkpoint，
   最多 100,000 个条目，解压后总计不超过 64 GiB。安装前后各执行一次只读完整性校验。
3. 若目标库已存在，则将其移至同级的 `<database-dir>.pre-restore-backup-<timestamp>-<id>`。
   成功后保留原库，安装或校验失败时尝试回滚。若在两次重命名之间中断，请先检查目标和输出的备份目录。
   不要通过删除锁文件绕过占用错误。
4. 恢复写入前核对链身份、状态根及各库对应的批次。手动回滚时先停止节点，将替换库移开，
   再把保留的原库移回原路径。`--snapshot-file` 只接受 ZIP 文件。

### 性能与空间

原生 checkpoint 可复用不可变文件。复制 WAL、完整性校验、全量扫描、压缩和解压都会产生 I/O。
请为暂存库和保留的原库预留空间，并在实际存储硬件上演练恢复后再确定恢复时间目标。

## 另请参阅

- `src/Neo.L2.Persistence/IL2KeyValueStore.cs` —— 接口,带完整 XML 文档。
- `src/Neo.L2.Persistence/RocksDbKeyValueStore.cs` —— 生产后备。
- `tests/Neo.L2.Persistence.UnitTests/UT_KeyValueStore.cs` —— 合约测试。
