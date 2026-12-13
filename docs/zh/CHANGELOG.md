# 中文版本：Changelog

> 对应英文文档：[CHANGELOG.md](../../CHANGELOG.md)
> 维护规则（2026-08-31 重定，见审计报告 §6 与 §10 第 19 项）：英文 `CHANGELOG.md`（逾万行、
> 700+ 个带日期条目）是唯一权威的逐条记录。本页是它的**中文重大变更摘要索引**，不承诺
> 逐条锁步：英文新增条目不自动触发本页更新，只有当一条变更属于重大类别（安全修复、
> 审计定案、生产完备性变化）时才在此补充摘要。安全结论与测试证据以英文原文为准；
> 本页转述不得降低或扩大英文结论的前提与限制。

## 尚未发布

- L2 RPC 参数错误在 HTTP 上统一返回 JSON-RPC `Invalid params`（`-32602`），不再表现为 CLR HRESULT。
  插件适配器返回故障任务，使 RpcServer 能映射原始 `ArgumentException`。覆盖错误链 ID、数字 `u64`、
  缺少参数、无效哈希、`getl2batchstatus` 第三个参数非布尔以及多余位置参数。
- SDK 一致性运行器的单元测试按每种语言四项真实环境测试计数（N3、N4、类型化 RPC、承诺终局）。
  2026-12-13 启用原生执行器和 RISC-V 宿主的隔离 N3/N4 运行通过：脚本测试 51 项中通过 49 项
  （其余 2 项要求 `PATH` 中有 PowerShell 7）、38 个程序集 4471 项无跳过、四语言 16 项真实环境测试。
  该结果属于使用预置 RPC 数据的本地回环验证，不是运营方部署或发布验收。
- `scripts/ci/verify_riscv_zkvm_local.ps1` 在 `$PSScriptRoot` 为空（脚本未以文件路径方式调用）时
  仍能解析仓库根目录：依次回退到调用命令路径与当前工作目录，并继续拒绝不含 `Neo.L2.sln` 的根目录。
  此前该门禁在参数绑定阶段即失败，既不构建也不投放 `neo_riscv_host.dll`，
  导致全量回归在没有原生宿主的情况下运行 RISC-V 套件。Windows 宿主库还导入 Cargo 不会放在其旁边的
  `libunwind.dll`：`PATH` 中没有工具链副本的运行会以 `DllNotFoundException` 失败。现在门禁会暂存该依赖，
  并在运行 .NET 套件前验证暂存后的库可以加载；无法解析时以 Win32 错误提前失败。
- 终局等待不再把节点已答复的承诺不一致报告为超时：Rust 和 TypeScript 此前会丢弃截止时刻之后到达的协议错误。
  四种 SDK 向承诺方法传入其他链的批次时统一抛出类型化的 `MismatchedChainId`，且不发送请求。
  共享向量新增 `getlatestbatchnumber` 扩展的两个用例（空链、大于 `2^53` 的批次号），`offlineRpcCases` 变为 16。
- 修复 SDK 示例夹具的安全等级冲突与证明类型名称缺失。四种 SDK 可通过隔离的 N3/N4 节点联调。
  运行器启动前会检查响应标识，执行期间若夹具更改或丢失则报告失败。
- 内置原子见证库随终局标记持久化完整 L1 承诺摘要，无 RPC 索引也能在重启后发现证明变化。
  回滚同时清理相关摘要。旧发布任务无法为替代批次推进对账高度。结算与 Gateway 计算大承诺哈希时复用缓冲区。
- 结算终局、重试、检查点和 DA 恢复统一发布 L1 原始证明，保留本地清单。
  终局交易前后、已对账高度轮询以及存在持久化终局摘要的重启恢复都会核对证明字节。
  各接收方的可变数据相互隔离，避免发布或回滚时影响其他接收方。
- 两种内置消息路由器按批次提交终局消息证明，遇到冲突时不留下部分结果。回滚能检测并发补发，
  重放可以补齐旧记录。单条写入继续可用，多条写入和回滚需要支持原子事务的存储。
- ZK 结算宿主在同一 RPC 事务发布终局批次、消息证明和提款证明。冲突时不留下部分结果，
  单条补发会核对已有批次和对应根。回滚与证明补发或替代批次发布发生冲突时停止并允许重试。
- 四种 SDK 新增按完整承诺查询和等待终局的方法，批次浏览器和提款证明页会核对同一快照中的状态与哈希。
  同高度替换或节点未提供哈希时停止确认。原有按高度查询保持兼容，RPC 拒绝多余参数和显式空高度。
- 内置 RPC 存储为已发布后回滚的批次保留 `Reverted` 状态，SDK 可及时结束等待。
  替代批次发布时原子清除标记。批次、状态根和资产映射读写均隔离外部可变对象，RPC 输出复用规范编码。

- 生产对账可终结 RollupHub 已记录的匹配 ZK 或多签待处理批次。交易内检查状态并使用链上原始证明，
  回读快照后确认结果。内存客户端也会区分待处理与挑战期，拒绝乐观批次绕过挑战窗口。

- 结算和 DA 恢复在一次 RollupHub 只读执行中核对同一批次的状态和承诺，异常组合会阻止进度推进。
  旧客户端读取承诺后复查状态，仍无法识别状态相同的替换。内存客户端隔离承诺、状态根和交易 ID 的可变副本。

- 普通队列查询、逾期检查和显式消费确认在删除记录前均核对 L1 队首。缺失条目不进入缓存，
  RPC 布尔值解析拒绝 0 和 1 之外的整数。
- 强制交易结算在联网前保存证明副本。使用同一 RollupHub 时，一次只读调用核对批次承诺、
  队首和消费标记。补交后若批次被替换，即使交易根相同也会停止确认。

- 强制交易封批前核对 L1 队首和消费状态。数据缺失、读取取消或跟踪记录冲突时保留记录，
  便于重试。内置存储按批恢复和确认交易。批次生成器在查询预留记录前保存交易副本，
  并拒绝声明数量与实际条目不符的来源。

- 中断的结算回滚先核验保留分支和归档分支，再恢复执行状态和撤回 RPC 记录。见证缺失或批次范围错误时，
  回滚保持待处理。内存库和 RocksDB 在原子清除回滚标记及后继清单时核对见证版本。
- 强制交易队列跨批次不得复用序号或倒退。普通提交、DA 恢复、重启和回滚执行相同检查，原批次精确重试仍可继续。
- Windows 上原生 SP1 执行器退出后，若临时副本仍被占用，执行和重放路径都会有限次重试清理目录。
  清理重试不会再次执行批次。
- 检查点恢复在历史扫描或读取 L1 状态根期间发现版本变化时，会丢弃本轮链头、存款和调用记录，
  重新扫描。挂起的回滚会阻止恢复结果对外可见。状态修复开始后若检测到历史变化，调用方需重新发起恢复。
  内存库与 RocksDB 在隔离回滚分支的原子写入里核对扫描版本，避免误移走新批次。
  RPC 存款索引也会按历史版本刷新，覆盖其他写入方追加的存款。
- 结算管线在执行和发布 DA 前拒绝已被其他批次使用的 L1 消息。独立 DA 恢复在重放前也核对历史。
  原批次的精确重试仍可复用已提交的见证。内置内存库和 RocksDB 在原子写入时核对历史版本，
  避免回滚后按旧分支追加批次。

- 启动时随已提交批次的扫描逐条核验入站消息，未配置路由器时也检查重复槽位。内置路由器
  保留已核验的调用摘要，自定义路由器仍收到完整消息快照。历史不完整或 RPC 路由器链 ID
  不符时拒绝确认。删除不存在的 RocksDB 标记不会写入日志或改变前缀修订号。

- 封批期间拒绝回调嵌套提交、重复确认和更换持久化接收器，避免异步回调等待自身完成。
  独立提交仍按顺序处理。回滚目标无效时保留当前批次和消息预留。启动时拒绝缺少检查点的
  消息历史和超出 Neo 区块范围的检查点。

- 分次配置 L1 充值和路由消息时保留双方。每个来源的消息在读取下一来源前固定。
  释放预留失败时保留原始错误，清理成功后才继续预留。持久化已成功的批次在同一分支
  重试时从消息确认继续。启动时先核验全部恢复记录，再确认两类消息。

- 批次构建器在追加时复制输入，封批后读取交易、证明和哈希不会影响原始数据。
  区块追加中断可保留此前区块和收件箱预留，检查点被拒绝后也能重试。强制收录只需一次建树，
  没有提款或消息的批次省去对应树的分配。

- 批次执行器在处理收件箱前固定自定义交易字节和批次上下文。NeoVM 和 RISC-V 在扩展回调后
  校验交易 ID，发生变化时回滚并释放 nonce。交易根和回执根按执行顺序逐笔归并，
  保留原有字节编码和奇数叶节点复制规则。

- Devnet 逐批重算演示交易的承诺，封批前拒绝意外的交易提款。提款证明仅在本地终局后发布。
  只读模式报告缺失证明，可写续跑会在历史和当前状态通过核验后补回。

- 桥接插件启动后首次载入 L2 配置时，同时绑定充值和提款处理器。重载同链配置保留处理状态，
  预先接入的充值来源与链号不符时拒绝变更。

- 自定义执行器的提款必须来自当前批次的 L2。同一发送方在批内不能重复使用序号。
  提款入树及终局证明发布时拒绝零地址、零资产哈希和无效金额。暂存和封批使用同一份记录快照。
  提款金额直接写入规范缓冲区，减少分配并保留原有字节格式。

- 消息和提款证明的发布与回滚共用校验时得到的叶哈希和证明字节。
  路由器和 RPC 存储的手工导入接口拒绝覆盖已有的不同证明，重启后仍允许原样重试。

- 两种消息路由器整批暂存出站消息。校验失败或提交前检测到取消时，计数、根和证明位置保持不变。
  请通过 `L2Outbox.Add` 或 `AddRange` 写入，通过 `GetSnapshot()` 同时读取两棵树的根和计数。
  发件箱的树不再接受直接写入。消息入树时拒绝重复或失配的哈希。
  终局消息证明发布时拒绝零收发地址和零序号，仍允许重复发布相同的有效证明。

- 小批量准备存款指令时跳过已处理记录，RPC 宿主按本次所需的名额补读。修复读取期间发生
  并发确认时，封批器跳过较小编号而选中已缓存的较大编号的问题。
- 修复调用方复用消息缓冲区后，待处理存款内容改变、原始调用无法释放或重复确认失败的问题。
  事件扫描器保留建立持久化游标时的合约地址。
- 统一消息哈希、编码、解码的类型检查和 1 MiB 载荷上限。构造消息、生成 Merkle 证明和终局证明时，
  隔离调用方可修改的地址、载荷和哈希，防止一份证明的改动影响其他证明或批次记录。
- 修复本地存款指令部分生成后无法整批重试、存提款记录超过百万笔后旧编号可被再次接受的问题。
  存款会校验 L1 来源和规范哈希。资产查询、提款记录和证明以独立快照返回，已封批的提款树禁止追加。
- 封批按名额读取存款和调用，每个路由器最多同时读取 8 条消息记录。异常记录不会造成
  部分预留，名额外的异常不会阻塞当前批次。合并来源时拒绝占用同一槽位的不同调用。
- 修复旧游标重扫导致已消费调用重新写入待处理索引、存款哈希缓存淘汰后重复领取的问题。
  路由器配置错误时也会释放事件库，便于更正后立即重试。
- 内存 L1 收件箱在入队时按来源链和 nonce 维护顺序，少量领取与确认消息时无需复制
  或排序全部待处理消息。入队时需要额外维护顺序。
- 批次生成器离线启动时一次遍历恢复检查点和 L1 收件箱。恢复收件箱时，历史断链或
  消息槽位重复会在提交执行状态前中止恢复。本地健康查询可复用已核验且历史未变的
  检查点，待处理批次数与恢复状态来自同一次读取。
- 修复迁移标记仍在时历史批次、强制交易预留和回滚尾部可能漏读的问题。按序读取与回滚会核对见证键，校验原始见证后补齐索引。若只剩索引而见证丢失则停止恢复。历史范围查询支持在扫描期间取消。
- 批处理增量维护强制交易预留序号，避免每次追加批次都重复读取全部历史见证。其他实例写入、回滚或整库替换会使快照失效。恢复旧库后会重新核对迁移标记，取消迁移后支持重试。
- Devnet 标明安全标签来自配置预览，单独显示实际 DA 模式、回执类型和存储介质。配置为 NeoFS 时也能看出本次运行使用的是内存模拟还是本地 RocksDB。
- 修复重复提交或旧库迁移遇到并发回滚时重建失效见证索引的问题。回滚时每个批次的见证只读取一次，检查点校验与归档使用相同字节。
- 每批按序读取最多 256 条待处理强制交易，并核对 RollupHub 的实时队首。查询期间发生回滚时会丢弃旧结果。读取范围外的预留交易也必须遵守队列顺序。逾期检测每轮只请求一次，最多检查 1,000 条待处理交易。
- 更新架构规范中的 DA、强制交易和治理接口说明，增加合约清单测试，核对 13 个方法的名称和参数顺序。
- L1 确认消费后，结算插件先更新强制交易队列，再将证明清单标为完成。中断后可重试，无需重新提交批次。操作说明已区分公开上报与需要授权的暂停、罚没。
- 治理回滚会恢复强制交易的序号和哈希。扫描器保留原游标，丢弃回滚前发出的过期消费查询结果。单独接入强制交易队列时也会采用传入的区块上下文，空队列不再扫描全部历史见证。
- 开发网结算客户端支持幂等提交、撤销后重提和链头回退。终局确认与交易查询按索引执行，挑战期限跨越 32 位时间边界时仍能正确判断。
- 没有新批次时，结算插件也会核对已终局的批次。治理撤销后，替代批次可以在 L1 仍显示 `Reverted` 时复用该高度。重试强制包含交易前会再次核对批次承诺。
- 治理回滚会恢复撤销分支中的存款和调用，释放未完成批次的预留消息，并将批次生成器退回保留分支。扫描器保留原 L1 游标，旧分支的提交会报告需要重放的 L2 区块高度。
- 批次执行落盘后，RPC 自动更新存款消费状态。离线启动会恢复存款索引，治理回滚会同步撤销相关批次、存款归属、消息证明和提款证明。
- 网页浏览器直接使用 TypeScript SDK，支持本地验算提款证明、核对存款目标链、生成桥接及水龙头命令。连续性审计不再把缺失批次或零次比较显示为通过。
- 四种 SDK 都会逐字段核对批次承诺字节，拒绝结构化根、区块范围或证明与原始承诺不符的响应。
- `neo-bridge withdraw` 在输出脚本前核对批次最终性和完整的 Merkle 路径。叶索引可从证明读取，支持指定提款根和在预期 L1 网络模拟未签名脚本。存款和提款命令均在最后一行输出脚本。
- 四种 SDK 拒绝批次状态码与名称冲突的响应。节点省略名称时，客户端按状态码补全。

- 后台结算合并请求时保留最高批次号，重启时从持久化检查点恢复。若还有批次等待处理，新提交后会复查一次状态，仅在核验前一批已终局后继续。

- DA 恢复在状态提交、证明生成或结果发布中断后可从已落盘的批次继续。恢复会核对 L1 承诺，保留已提交的交易 ID，回读已持久化的证明清单，确认终局后才发布结果并通知证明服务清理工件。
- 启动时先核对完整批次历史、L1 承诺和终局状态根，校验通过后再更新结算标记并发布结果。
- 首批终局后的重试核对 L1 已记录的承诺，首次提交仍核验注册时的创世根。离线启动会在本地完成中断的回滚。
- 关闭结算遥测后不再为指标反复扫描待处理的证明。显式状态查询和启用后的指标仍读取未完成的结算记录。

- RocksDB 托管批次复用私有快照中的字节，在获取写锁前生成有序差异。即使无变更，提交前也会核对完整状态。
- 两种状态根计算器均在扫描时检查取消请求。通用存储与见证共用规范的叶子编码，保留各自的尺寸限制。

- 内置 NeoVM 与 RISC-V 批次执行器搭配真实状态根计算器时，会核验完整前状态，在同一快照中暂存收件箱和交易写入，冻结后计算最终状态根并一次提交。失败时释放本批 nonce，跨批并发预留冲突会中止后来的批次。
- 内存存储使用独立索引共享不可变字节。实际状态根路径需提供真实创世根，根计算器和非空收件箱处理器需支持 `IBatchStateBinding<T>`。

- 修复自定义执行器脚手架生成的 README 和测试注释中的标点乱码。
- 内置 NeoVM 和 RISC-V 执行器在应用 L1 消息前验证时间线并解码全部交易。N4 交易哈希拒绝多余尾部数据和非最短的长度编码，封批前核对交易 ID 和失败回执的执行效果。
- 提交前收到取消请求时，丢弃暂存写入并释放发送者的 nonce。只有已完成的回执才进入本地保留队列。底层提交错误会中止批次并向调用方传递。

- 交易暂存层按条件写入时实际读到的值核验提交。相互抵消的写入仍需核验，执行效果只记录净变更。非原子后端会尝试恢复全部已写入的键，并报告所有恢复错误。
- 前缀、范围和反向查询直接合并底层有序快照与暂存变更，保留查询结果的独立性，避免再次复制全部底层数据。

- 有序状态快照一次扫描即可计算状态根或单键证明。SP1 状态见证和原生执行结果检查共用该计算路径。状态证明按声明的树宽检查末尾节点复制规则，已有状态根和证明编码保持一致。
- RocksDB 关闭后拒绝新操作，已经开始的扫描仍能读完快照。最后一个迭代器释放时关闭原生句柄，避免截断结果或等待调用方手里的迭代器。

- RocksDB 扫描不再将原生迭代错误视为正常结束，表损坏时会拒绝快照验证和全量状态替换。Windows 下创建 checkpoint 支持 UTF-8 路径。
- `rocksdb-backup` 和 `rocksdb-restore` 可用 `--database-dir` 指定实际目录。备份生成 SHA-256 摘要，恢复时先核验摘要，旧 ZIP 仍执行原生校验。保留天数仅记入清单，命令不再按文件名批量删除旧归档。

- 部署报告导入统一使用一份已核验的链配置，保留等价 JSON 文件的修改时间，遇到冲突停止写入，重试时补齐缺少的文件。模拟报告仅可用于注册预览。旧版部署优先使用报告中的 ChainRegistry 注册，缺少该项时使用 RollupHub。

- 创建链时保留已编辑的配置，初始化沿用配置中的 DA 模式。执行器脚手架支持自定义路径，输出实际项目命令。模板说明区分了配置项和应用需实现的功能。
- 创世初始化先核对链 ID，保护已有清单的状态，强制替换无清单的 RocksDB 数据前先保存快照。注册和两条结算构建路径拒绝缺少链 ID 或链 ID 不匹配的清单。注册预览显示实际创世根和路径，广播参数不全时返回错误。

- SP1 执行器完整校验交易、收据、Gas、提款和出站消息。提交状态前从持久化记录重放，每次调用都核对独立副本的摘要。编码器减少大块内存复制，重放前只扫描一次完整状态。
- 真实原生执行检查覆盖 RET 和 RET/ABORT 两种批次。Windows 的 Cargo 包装脚本测试改用 Git Bash。

- 持久化 devnet 续跑前逐批核验证明、本地 DA、存款索引和状态连续性。批次数为 0 时必须指定 `--data-dir`，各库以只读方式打开。程序记录执行器和有效标签，并拒绝缺少原生状态或状态不符的 NeoVM 目录。中断恢复会检查提交前后的状态根，防止重复入账。证明绑定实际消费的存款和区块范围。启动时检查命令行参数及显式配置文件，演示交易失败时停止。
- Devnet 的 HTTP 自检核对指标快照和已确认的末批，就绪探针失败时返回非零退出码。封装耗时覆盖执行至本地确认。
- RPC 存储拒绝过期实例覆盖或确认已变化的批次，本地 DA 重试时核对已有内容。

- RPC 恢复时校验批次键与存款标志，保留完整的无符号 64 位批次号。资产改绑使用原子批量写入，第三方存储需提供对应能力。浏览器在最大批次号处停止，`tail` 遇到内部断档返回 4。
- 四种 SDK 区分空链和缺失字段，轮询超时后不再发起新请求。C# 单次请求超时覆盖正文读取，Rust 增加默认请求头。初始化、启动和注册等命令先检查目标链 ID 并拒绝重复的 JSON 键。显式配置的枚举只能使用单个名称。复制节点配置时保留 UTF-8 文件头。
- 批次编码器支持直接写入调用方缓冲区，RPC 和兼容接口共享规范布局。补齐中文发布和审计文档。

## 本页用途

英文 `CHANGELOG.md` 是项目历史变更的完整权威记录。本页为中文读者维护一个重大变更索引：
按日期倒序收录安全修复、审计定案与生产完备性变化的摘要条目，并有意容忍遗漏 ——
本页缺失某条目不代表该变更未发生；需要逐条证据时以英文原文为准。

## 中文摘要

- 2026-11-17 B-2 验收边界与证明 CI 资源控制：新增两项进程重建恢复回归，覆盖 finalized L1 nonce 已持久化、批次消费尚未确认的窗口；重建后的 router／deposit source 必须恢复原 canonical message，且不能重放 finalized cursor 或提前消费 nonce。该窗口审计未发现额外生产代码缺陷，现有 durable scanner 与来源恢复逻辑已提供所需语义。新增中英文 [B-2 小规模真网验收清单](./audit/b2-live-acceptance-2026-11-17.md)：要求正数 fee readback、有资金付款与余额对账、FAULT 原子回滚、外层交易大小判定、有界 RPC／CLI 负载、重启恢复和精确候选 commit 的脱敏留证；初始预算固定并发 1、最多 8 笔成功付费入列、最长 10 分钟，只是防跑飞上限，不是吞吐结论或已完成的真网证据。删除真实 SP1／Gateway 证明的周期排班，改为发布负责人批准后手动 release dispatch；普通 PR／`master` 保留快速 encoding gate 并要求真实证明矩阵 skipped，不自动重试或重复昂贵运行，既有只读 SDK 排班未修改。聚焦 Messaging **74/74**、Bridge **106/106**、部署／文档 **108/108** 通过；最终串行 solution **3011 通过／0 失败／4 条件跳过（3015）**，跳过项为 1 项 opt-in 原生执行器和 3 项实时 SDK。私网指南同步当前 **3 项 canonical-only 真实 RPC 测试**，不再描述已删除的旧 ABI 套件。未触发 CI、部署、广播或真实证明；B-2 真网验收、B-3 目的链交付与生产 DA 独立恢复及 G 项仍开放，仍非主网就绪。

- 2026-11-17 B-3 入站消息持久化可靠性：原 `RpcMessageRouter.DequeueL1MessagesAsync` 在读取时就写入内存 consumed 集，批次持久化失败会丢消息；重启后 consumed 集消失而 scanner nonce 仍在，又可能重复入批。现 `IMessageRouter` 统一为 reserve → durable persist → confirm／release，确认校验完整消息及 canonical hash、支持幂等，已确认 nonce 不得重新注册。deposits 与 router calls 均在批次持久化成功后确认，之前失败则释放；确认失败保留 pending batch 供幂等重试。新增 sink durable-message 恢复入口，重启接受新区块前从连续 committed canonical artifacts 校验并重建两类来源的消费状态，Deposit／Call nonce 独立。恢复当前扫描全部 durable artifacts，启动成本随历史线性增长，未做大规模性能验证。未上线系统仅支持 SharedBridge `getL1ToL2Message`，缺方法、VM FAULT、畸形响应直接失败，不提供 raw payload、`getL1ToL2`／`isConsumed` 回退。真实 Kestrel／NeoVM 测试执行生产 `sendMessage`，并以可返回合法消息的旧方法探针证明没有回退。聚焦 Messaging **73/73**、Batch **73/73**、Settlement **173/173**、Persistence **80/80**、Integration **62/62**（含真实 RPC **3/3**）通过。最终串行 solution **3007 通过／0 失败／4 条件跳过（3011）**，跳过项为 1 项 opt-in 原生执行器和 3 项实时 SDK。中间一次集成失败是测试桩仍模拟旧回退，已修正 fixture，没有恢复生产兼容。未触发 CI、部署或真实证明；目的链交付、生产 DA 独立恢复、有资金部署及 G 项仍开放，项目仍非主网就绪。

- 2026-11-17 B-3 SharedBridge canonical message ABI（历史时点记录，后续版本已取消旧 ABI 回退及迁移要求）：原 `sendMessage` 只保存 raw `messagePayload`，sender 和 targetContract 仅在事件中，无法满足 RPC 预期的 61-byte canonical header；旧真实 RPC 测试直接预置 canonical storage，因而掩盖了生产入队缺陷。现合约存储与 `MessageHasher.EncodeMessage` 完全一致：L1 source 为 0、整数 little-endian、类型为 `Call = 2`，payload 上限 **65474 bytes**，完整 storage value 不超过 **65535 bytes**，null／超限在 nonce 分配前拒绝。RPC 统一使用 `MessageHasher.DecodeMessage`，拒绝未知类型与畸形编码，并在入站前核对 source／target／nonce；旧 raw payload 继续 fail closed，已有队列必须由运营方迁移或处置，不宣称无缝原地升级。新增真实 VM 2/2、Messaging 74/74、真实 HTTP/RPC 6/6 通过，真实 RPC 测试已实际调用生产 `sendMessage`。最终串行 solution **3009 通过／0 失败／4 条件跳过（3013）**；首次默认并行运行的一项模拟 Gateway 文件队列超时，隔离 1/1 和最终串行 Gateway 116/116 均通过，未运行真实证明。SharedBridge NEF 为 **13305 bytes**，SHA-256 `4277d303eeaec944c855bcec05afa39c92bb3314e4ca79113839453c43f0bf9a`。未改变 321-byte commitment、384-byte V2 public inputs、queue binding、Rust guest 或 ELF／VK；未触发 CI、部署或真实证明。旧队列迁移、目的链交付、DA 独立恢复与 G 项仍开放，项目仍非主网就绪。

- 2026-11-17 B-2 强制包含费用与 DoS 边界：生产 `neo-hub-deploy` 现在强制正数 RollupHub `setFee`，部署后执行 `getFee` 读回；默认 0 仅保留开发路径，原生 GAS 固定，费用留存在 RollupHub，旧 fee-recipient 选项明确拒绝。补上缺失的 `OnNEP17Payment`，严格校验原生 GAS 调用者、正数等额费用及交易 sender。实测还发现 102400 字节数组与 null 比较会触发 NeoVM 65536 字节 comparable-item 限制，以及 `60 + 102400` 字节 entry 超过 Neo core 65535 字节单 storage value 上限；现分别用直接长度检查与续块存储修复，`getForcedInclusion` canonical 编码、321-byte commitment header、384-byte V2 public inputs 和 queue binding 均不变，未改 guest 或 ELF／VK。C# 哈希与 execution payload 在交易复制／数组分配及 canonical parse 前拒绝空交易与超过 102400 字节的交易；RPC 在 entry 切分前执行同一上限，但不限制底层 HTTP／JSON 响应已发生的分配。真实 NeoVM 覆盖收费与回滚、非 GAS／错误金额、存储 65475／65476 字节分界、最大交易重建及队列读取；102400 字节入队实测 86,994,584,500 datoshi，小交易为 106,432,690 datoshi，均非目标网络有资金钱包成本，也不保证最大内层交易的外层 L1 调用满足 102400 字节限制。聚焦 106＋146＋46＋387 项通过；完整本地 solution **3002 通过／0 失败／4 条件跳过（3006）**，其中 1 项为 opt-in 原生执行器、3 项为实时 SDK。目标网络 fee readback、有资金部署及 RPC／CLI 压力验收仍开放，B-3 与 G 项未关闭；未触发 CI、部署或真实证明，仍非主网就绪。

- 2026-11-17 B-1 强制队列身份绑定：新增 384-byte V2 public inputs，保持 321-byte commitment header 与偏移 284 的 `publicInputHash` 不变，在偏移 352 追加 `forcedQueueBinding`；历史 352-byte V1 不再允许非零强制队列消费。绑定覆盖 chain ID、起始 nonce、count 及每项 nonce／txHash，非空批次从真实 L1 queue head 连续消费且最多 256 项，空集合仅允许 `startNonce=0、count=0`。RollupHub 从已验证 storage entry 独立重算，Rust 校验前导位置、canonical Merkle path、连续 nonce 与 txHash，生产 RPC 使用四参数 `submitBatchV2`／`submitAndFinalizeBatchV2`。批次 ELF／VK 更新为 `786c5c54f4cdc4973ffe758c396c172fd1e83164869b5fc38746b0414539875e`／`008e89f1d4ee95f6d7b7a5b35fbc872e31a96a43d6cfa6b53e0ed1da868329a8`，Gateway ELF／VK 更新为 `eccc1234940b9460cce07d81e8a0f14667ce589570c5c78852118ecc97ff1e90`／`00e675b187495f38275f21c6849569f568e94acce8485a5d3083d275ed6dee20`。最终本地证据为 .NET **2991 通过／0 失败／3 跳过（2994）**、五包 Rust **136 项非 ignored 通过／0 失败**；ignored 的终端证明与错误 public-input 拒绝 **2/2**、Gateway 递归证明 **1/1** 已分别实际执行通过。完整 Rust 首次运行发现并修复了 CLI 测试仍用 V1 求期望摘要的问题，随后全量复跑通过。以上只是本地工作区证据，不替代冻结候选 commit 的正式 CI、部署验收或独立审计，仍非主网就绪。

- 2026-11-17 SP1／Gateway 固定工件同步：Rust 交易解析已对齐 Neo 的重复 signer scope 项语义，并修正根深度为 3 的嵌套 witness 校验。由于 guest 语义改变，实际重建并刷新批次 ELF SHA-256 `6012144d9908577289712cff9ad1488e2322f9eaf5b86b3c87180aa07ca20be6`、批次 VK `000e959c9df6444d89b31597fda8b8dd446b296d59714886a436308790511627`、Gateway ELF SHA-256 `db8545a55851890fbbad39efae6a5bff2fd1baa6df95603ca7fcfe7439432c13` 和 Gateway VK `00d7f506177149b7b7628f08653a309527a4a3da85b1b2a9c1c648a048c13101`；同步重编译验证器、重新编码两个 witness 并生成 356-byte 正例 Groth16 向量。真实 host committed-vector 验证 1/1、完整 SP1 合约单元测试 11/11 通过，但不替代独立打包候选的终端与递归证明发布门禁。

- 2026-11-16 RISC-V freshness 工具链兼容修复：`polkatool 0.32.0` 生成的 `target-pointer-width` 是字符串，固定的 `nightly-2026-08-28` Rust 目标规格解析器要求整数，原组合会在编译 guest 前失败。`external/neo-riscv-vm/scripts/regenerate-guest-blob.sh` 现规范化该字段。WSL2 实际重建通过，`guest.polkavm` 与固定 blob 逐字节一致，SHA-256 为 `c350ee017776ca87133eb91df455b0fe293e609d008aceca73f5121e42e42916`。临时 Linux 验证副本的 CRLF→LF 转换已记录；该结果不是正式 CI 发布门禁或 PolkaVM 有效性证明，`external/neo-vm-rs` 的 61 个既有修改仍排除且未触碰。

- 2026-09-01 执行看到的是逐区块头，而非 batch 级冻结值（H15）：一个 batch 跨多个 L2 区块，但
  两个执行器此前给批内每笔交易同一个 batch 级头 —— `PersistingBlock` 映射自
  `blockContext.L1FinalizedHeight`/`FirstBlockTimestamp`，`Runtime.Time` 与区块索引按 batch 冻结，
  正是审计点名的表面。现以内存态 batcher↔executor seam 携带逐区块时间线：`L2BatchBlock`
  （BlockIndex/BlockTimestamp/TransactionCount）经 `BatchExecutionRequest.BlockTimeline` 传递，
  `ITransactionExecutor.ExecuteAsync` 按交易要求 `L2BlockContext`，两个执行器都从被归属的时间线条目
  映射 `PersistingBlock.Index`/`Timestamp`，零交易条目不承载执行。两端 fail-closed：
  `BlockTimelineValidator` 拒绝空时间线配交易、索引不连续、时间戳回退、越界、计数不合、首条目
  未锚定 firstBlock、条目数不覆盖区块区间；`SealedBatch` 构造时校验、执行器重校验、
  `ToExecutionRequest` 在有交易而无时间线时拒绝。pin 套件在合并前抓到真实缺陷：
  `BuildBlockTimeline` 按 `FirstTxPos` 切分导致 run 0 吞掉的 forced-inclusion 交易计数消失，
  任何含 forced inclusion 的 batch 都会被拒绝封存 —— 现 run 0 折叠其前所有交易。配套规范决策冻结
  字节格式：`BatchBlockContext` 5 字段形状不变（其哈希是 public-inputs preimage 的
  `blockContextHash`），时间线仅内存态、不进 `ExecutionPayloadV1`/witness/任何已提交输入；
  `doc.md` §7.2.1（新增）+ §8.1 与 `SPEC.md` 钉住头语义，并在 payload V2（需 Linux `cargo prove`
  重建 guest blob）之前禁止确定性合约读取 `Runtime.Time` 或区块索引。证据：RISC-V 捕获
  `context.PersistingBlock`、NeoVM 跑真实 `System.Runtime.GetTime` 脚本（旧 batch 值如今 FAULT），
  约 30 条 fail-closed 反向；Batch 72/72、Executor 121（1 原生跳过）、Abstractions 94/94、
  RiscV 32/32，全 solution 退出码 0。安全结论与测试证据以英文 CHANGELOG 原文为准。

- 2026-09-01 Merkle inclusion 绑定到唯一位置，链上链下同步收紧（C2 + V5）：三条链上 Merkle 折叠
  此前都接受任意重标签的 leaf index —— 折叠只消耗 index 的低位，在 leaf `i` 上有效的 proof 在
  `i + 2^k` 上同样有效，inclusion 绑定的是 leaf 哈希而非唯一位置。`SettlementManager` 的两条折叠
  （`verifyWithdrawalLeafWithProof`、`verifyStateLeafWithProof`）现以 `index != 0` 终止条件收尾；
  审计计数漏掉的第三处未设防折叠 —— `RestrictedExecutionFraudVerifier` 结构性 pre/post
  storage-proof 路径 —— 以扩展既有 `IsCanonicalLeafIndex` 守卫收口；`EmergencyManager` 委托状态
  折叠、原样继承收紧。链下 `MerkleTree.Verify` 把 `PathBitmap` 绑定到 index 自身的位并要求 index
  被证明深度完全消耗（与链上终止条件相同的接受集）。无字节格式变化：合法 proof 不受影响，只有
  重标签或自相矛盾的 proof 被移出接受集。`UT_SharedBridge_Vm` 去掉 `→ true` 桩，改跑真实
  ChainRegistry + SettlementManager + SharedBridge 与手写 proof，并以红 → 绿执行证明：对修复前的
  已提交 artifacts，三条重标签反向测试失败 —— SharedBridge 那条是真金白银付出去的（3 失败 /
  9 通过）—— 用钉住 nccs 重签两个合约 artifacts 后同套件转绿（四个受影响 VM 类 52/52；状态单元
  测试 124/124；全 solution 绿）。安全结论与测试证据以英文 CHANGELOG 原文为准。

- 2026-08-31 FFI panic 边界恢复可展开（H14）：`external/neo-riscv-vm` 此前在 **两个** profile
  （`[profile.release]` 与 `[profile.dev]`）下都设 `panic = "abort"`，而 `neo-riscv-host` 的十个
  `catch_unwind(AssertUnwindSafe(…))` FFI 分支 —— 把执行核心内部的 Rust panic 转换成回呈给
  Neo 的 `FAULT` receipt 的表面 —— 无物可捕：进程会在十个分支中任一分支的首次 panic 处死亡，
  一次普通故障即变成 sequencer 宕服（H1 的 Rust 侧孪生）。两个 profile 现已恢复展开；guest
  有意保留 abort（其 PolkaVM 目标没有展开器），由 `regenerate-guest-blob.sh` 传入
  `-C panic=abort` 实现（该脚本同时持有 `-Z location-detail=none`，见 guest blob 条目），
  blob 语义不变而标志只活在一处。实测而非假设（release lane，47 项 opcode/parity 执行套件）：
  **解除后 16.99 s 对审计自己 abort 基线的 17.09 s，两次均 47/47** —— 展开在 guest 热路径上的
  代价不可测量。完整 host 套件在 release 下 305/305 全绿，含新编译期守卫
  `crates/neo-riscv-host/tests/panic_unwind_boundary.rs`（断言 `!cfg!(panic = "abort")`），
  任何未来的 abort profile 回归都会让 dev 与 release 两条 lane 失败。另一修复方案（显式
  `extern "C"` 捕获表面）有意不取：那十个分支本身就是该捕获表面且已复活。子模块提交
  （`765bc27`）经 C3 gitlink bump 落地，父仓库侧变更为纯文档。
- 2026-08-31 RISC-V guest blob 恢复新鲜，并由 CI 门禁保持：此前每一条 RISC-V 测试执行的
  已提交 `guest.polkavm` 都落后 guest 源码三轮安全加固，且没有任何机制能发现；发布打包路径则
  无条件重建 —— 测试认证一个二进制、发布的又是另一个。现 `build.yml` 在每个事件上运行
  `riscv-guest-freshness` job：以 guest 源码重建 blob（工具链钉在 `nightly-2026-08-28`，经
  `dtolnay/rust-toolchain` action 安装、其 ref 以 commit SHA 钉住 + `polkatool 0.32.0 --locked`），`git diff --exit-code` 比对已提交字节，漂移即失败；该检查已
  加入 `master` 的 required contexts，漂移在 PR 时即被拦截。发布清单 §6（EN + zh）写明红/过期
  时的阻塞规则。真实重生成双重印证了发现：已提交字节重建出不同的 SHA-256，且 guest 在当前
  nightly 把 Rust 2024 `unsafe_op_in_unsafe_fn` 与未经 `unsafe()` 修饰的
  `no_mangle`/`link_section` 属性升为硬错误后已完全无法编译。子模块分支
  （`r3e-network/neo-riscv-vm` `ci/guest-blob-freshness`）等价修复 C ABI 内存内建函数与该属性、
  重生成 blob，父 PR 更新 gitlink；`cargo test -p neo-riscv-host` 对新 blob 302/302 全绿，
  含 47 项 opcode/parity 执行套件实跑。blob 字节追踪的是整个日期戳工具链而不只是 rustc 哈希：
  浮动 nightly 的首次重生成（`7bd373a1…`）与钉住 `nightly-2026-08-28` 的重建（`2389ab52…`，两次
  运行确定性一致）rustc 哈希相同、字节不同，且门禁首次 CI 运行即在 runner 浮动 nightly 上
  实证了跨工具链漂移。门禁现钉住工具链，升级流程写入 workflow：升级钉住的 `toolchain` 输入
  （及可选的 action SHA ref）并用同一钉住的 `CARGO_NIGHTLY` 重新落地 blob，一次变更内完成。
  blob 字节还曾追踪构建机器本身：`#[track_caller]` panic 位置把 cargo/registry/rustup 绝对路径
  烧进 blob 的 rodata（门禁第三次红灯），再生脚本现传 `-Z location-detail=none`，路径类字符串
  归零。但产出编译器宿主构建之间的布局级差异依然存在：门禁第四次红灯捕获到同尺寸（300,023
  字节）、约 21k 字节重排的 blob —— Linux runner 对 Windows 本地构建，且没有任何旗标组合能
  弥合 —— 因此 Linux runner 是规范产出方。漂移时门禁把再生 blob 作为 `guest-polkavm-regenerated`
  artifact 上传；落地该 artifact（而非本地再生，其布局可能不同）才是让红灯转绿的路径，流程写入
  发布清单 §6（EN + zh）。审计修复 (2)/(3) 有意不取，
  理由见审计 §3 C3 状态块。
- 2026-08-31 nightly SP1 release-gate dispatch，并把发布阻塞规则写成文字：唯一产出真实
  batch 与递归 SP1 proof 的 CI job 此前仅限 `workflow_dispatch`，而必需检查 `sp1-host` 在其余
  事件上断言重型 lane 为 `skipped` —— SP1 栈里的回归无法让作者看到的任何东西变红。定案：nightly
  排班拥有该 dispatch（cron `47 3 * * *`），`sp1-release-gates` 的 `if` 与 `sp1-host` 的成功
  断言均同样接受 `schedule`，沿用 sdk-conformance 的先例；PR/push 行为不变（重型 lane 仍
  skipped），断言改为每晚被行使。merge queue 归属被否决（仓库不用它，且逐 PR 重跑会乘上资源
  成本）。发布阻塞规则写入 `docs/release-readiness-checklist.md` §6（EN + zh）：nightly 失败或
  从未成功即阻塞发布，直到发布候选 commit 上手动 dispatch 三条 lane 全绿。钉住 `build.yml` 文本的
  CI 门禁自测同步更新：双事件 `if`、双事件 bash 分支，以及由"禁止 schedule"反转为正面钉住 nightly
  cron；PR/push 下断言 `skipped` 的不变式保留。

- 2026-08-31 Dependabot ignore 注释与其描述的告警状态对齐：cargo `ignore` 块的注释此前读起来像
  "这两条已处理"，而 Security 标签页三条告警全部仍然 open —— `ignore` 抑制的是更新 PR、不是
  告警。注释现在写明机制（告警以受追踪的接受风险保持 open）、点名全部三条在案 GHSA 及严重度、
  指向两份文档，并解释 `p3-symmetric` 不在清单里的原因（无已修补版本，Dependabot 永远不会为它
  发起更新 PR）。同时纠正一处引用：笔记所引的 lru 告警 id `GHSA-qqmc-hwqp-8g2w` 是另一条（2022
  年、use-after-free）lru 记录，在案告警是 `GHSA-rhfx-m35p-ff5j`。未轮换任何钉扎，ignore 集合
  不变；§10 第 17 条的第二个子动作（请 Succinct 把 Plonky3 0.4.3 challenger 修复合进 fork）已
  定案为"要问"，发起询问属外部沟通、留给维护者拍板。

- 2026-08-31 batcher 的 commit 处理器故障现在停插件、不停节点：核心对 `Blockchain.Committed`
  处理器异常的默认策略是 `StopNode`，batcher 内一次瞬态 sink/executor 故障会杀死整条链（审计
  H1）。`L2BatchPlugin` 现在带上审计时 grep 证明全 `src/` 都不存在的那条第一方覆写
  （`ExceptionPolicy => StopPlugin`），并且处理器在重新抛出之前先经持久 persist/ack 路径重试
  一次待持久化的 sealed batch：恢复成功的瞬态故障到不了核心分派；覆盖先行，四条新测试
  （救回不传播 / 重试也失败则重抛原异常且 batch 仍被持有 / 禁用不调用 / 策略为 `StopPlugin`），
  `Neo.Plugins.L2Batch.UnitTests` 70/70。其余 L2 插件保持核心默认。

- 2026-08-31 SP1 队列读路径容忍瞬态共享冲突并始终类型化失败：两个读漏斗
  （`AtomicFileQueueTransport.ReadBoundedPathAsync`、`Sp1GatewayProofProver.ReadBoundedFileAsync`）
  的裸 `File.ReadAllBytesAsync` 曾在全部类型化守卫之外，过滤驱动短暂持有刚改名的文件即以裸
  `IOException` 逃逸（全量两次运行测得一次失败）。现对两处统一给出既有重试惯例：瞬态
  `IOException` 在 2 秒窗口内以 50 毫秒间隔重试；重试耗尽的 `IOException` 明确归入协议的
  `InvalidDataException` 家族并保留内层异常。
- 2026-08-31 结算对账节奏接管挑战窗口过期：`OptimisticChallenge.FinalizeIfPastWindow`
  此前在树内没有任何调用方，Optimistic 链的终局化只能依赖"有人记得去调用"。归属定案为
  `Neo.Plugins.L2Settlement` 的对账节奏：新增 `ISettlementWindowFinalizer` 能力接口，
  pipeline 的 Challengeable 分支在链上截止期过后首次对账即提交终局化并持久记录
  `SettlementFinalized`；生产接线由新的 `OptimisticChallengeHash` 配置键门控，留空保持
  旧行为。无合约改动，`docs/launching-an-l2.md` 已写明归属。
- 2026-08-31 结算摘要绑定块区间：public-inputs preimage 从 332 扩到 348 字节，
  `firstBlock`/`lastBlock` 进入 settlement 合约验证的摘要；合约与全部消费方（gateway guest
  重建、SP1 host、witness artifact、golden 向量、三份 hex fixture）同次迁移，SettlementManager
  NEF 用钉住的 nccs 重发，三份 golden 摘要重钉。全量 38 程序集 / 2,943 测试 / 0 失败；
  Linux SP1 通道重跑前三处 dispatch-only 钉住点仍描述旧公式（审计报告 §11 记录）。
- 2026-08-31 devnet 按配置路由证明类型：runner 读取配置 `proofType` 而非硬编码 Multisig，
  不兼容的标签/证明配对在构建任何东西之前以退出码 2 拒绝。
- 2026-08-31 V2 跨边界编码对齐：321 字节 commitment 头、348 字节 public inputs、91 字节
  chain config、48+32·N proof 分帧，通过两侧都不拥有的共享 golden 向量互钉
  （.NET 编码器 ↔ 部署 NEF ↔ Rust 三腿，`tests/Shared/CanonicalEncodingVectors.cs`）。
- 2026-08-31 V2 文档半：`ChainMode.L2RiscV` 从未存在（执行引擎由 `--vm`/`--executor` 选择，
  `ChainMode` 不做运行时分发），public-inputs 编码器不是 L1 ABI。
- 2026-08-31 H18：`SecurityLevel ⇒ ProofType` 规则曾有四处实现、两处互为拷贝且三对判错、
  `Settled` 无 CLI 行；现在 `Neo.L2.ProofRouting` 是唯一 off-chain 表，链上
  `IsProofTypeCompatible` 以 `[Safe]` 暴露，`tests/Shared/ProofRoutingExpectations.cs`
  是两侧都无法改写的第三参考。
- 2026-08-31 §7.1：生产锁覆盖 pauser set 与 challenge 窗口/赏金，直接路径加锁并配套
  payload 绑定的 `*ViaProposal` 双胞胎。
- 2026-08-30 执行式子系统审计报告：七轨逐子系统"审计+验证"（RISC-V VM、SP1 zkVM、桥/资金
  路径、batch/state/DA、settlement/challenge/反审查、治理/遥测/CLI/RPC/文档），结论
  `C1`–`H19` 与 `V1`–`V8`，EN+zh 双语入库（`docs/audit/` + `docs/zh/audit/`）。
- 2026-08-30 C4：被接受的欺诈证明不再卡死其刚证明有欺诈的链（challenge 窗口清除、重提交
  重武装；VM 复现测试 + 链上阴性对照）。
- 2026-08-30 V4：40 个在 Windows 从未执行的测试现在执行（sln 探测替代脆弱的仓库根遍历）。
- 2026-08-30 H16：暂停链现在同时停止 finalize 而不只是入金（`FinalizeBatch` 断言
  `ChainRegistry.isActive`；`RevertBatch` 有意不设防，保留事后修正能力）。
- 2026-08-30 H17：跨链 finality relay 从仅文档变为可部署（deployer 驱动 gateway 全局根锁引导）。
- 2026-08-30 V8 审计：仓库唯一的 Rust 依赖门禁（cargo audit）看不到 Dependabot 报的三条公告
  （RustSec 与 GHSA 图谱不同）；SP1 6.2.1→6.5.0 按字节对比不修复任何一条（两处被点名文件
  逐字节相同，且无更高 `-succinct` 构建），升级在证据前被拒绝。
- 2026-08-30 V6：唯一绕过注册表的指标在崩溃路径上；现为 `MetricNames` 常量、导出的
  Prometheus 名不变并由测试钉住，调用点由
  `EmissionSites_UseMetricNamesConstants_NotRawLiterals` 守卫。
- 2026-08-30 H19：反审查 deadline 现在部署路径即有界（`[60, 86400]` 与 owner 路径同一对
  常量；`enqueuedAt + deadline` 的 mod 2³² 截断风险以测量定案）。
- 2026-08-29 C1：SharedBridge 存款与 MessageRouter 条目在 batcher inbox 中按 family 去重，
  不再互相挤占或重复排空。
- 2026-08-29 H12：三个 owner 可重写信任根（OptimisticChallenge 窗口/赏金、pauser set 等）
  单向 `LockGovernance`；`SetOwner` 保留为密钥轮换路径，由合约 manifest 不变量测试背书。
- 2026-08-28 SP1 6.2.1 传递性公告（Dependabot High + 两条 Medium）以文档定案：无法从当前
  依赖图修复；`.github/dependabot.yml` 以 `ignore` 静默更新 PR（公告仍在 Security 页保持开放）。
- 2026-08-28 Windows 本地测试 fixture 逃离 JSON 路径转义。
- 2026-07-15 协调依赖维护：覆盖率收集器保留在 6.0.4，因为 10.0.1 会改变可执行行
  统计集合，并使同一提交在 90% 覆盖率门槛附近发生抖动；未来升级必须配套显式的覆盖率
  基线迁移。Ethereum watcher 将
  `sha3` 升级至 0.12、`toml` 升级至 1.1.3，并原子更新 Rust lockfile；GitHub
  workflows 同步升级至 `actions/checkout` 7、`actions/cache` 6、
  `docker/setup-buildx-action` 4、`docker/login-action` 4 与
  `docker/metadata-action` 6。
- 2026-07-15 SP1 release gate 并行化：明确执行 release validation 时，workspace release、
  真实 batch 证明和真实递归 Gateway 证明拆分到三个独立且版本固定的 SP1 runner。
  Pull request 与普通 master push 只运行快速 .NET、合约、原生执行与 Rust 兼容性门禁，
  不重复生成证明；operator 通过 `workflow_dispatch` 显式执行 release-grade lanes。两个证明
  lane 使用 SP1 上游 worker 参数串行化 core/recursion 工作，限制 trace buffer 与 shard
  大小，并在标准托管 runner 上执行 4 GiB guest 内存上限；每条独立 lane 保留 120 分钟的
  生产证明预算；Groth16 证明模式保持不变，也不允许 mock/dummy fallback。
- 2026-07-15 ChainRegistry 准入与治理状态闭合：`ChainRegistry` 在跨合约边界先以完整
  `BigInteger` 校验 `GovernanceController` 返回值必须严格为 0、1 或 2，再转换为 `byte`；
  负数、未定义值及 258 这类截断值都不能被误判成 permissionless，也不会写入 chain config
  或 genesis root。`LockGovernance` 现在同时冻结直接更新路径与 controller 信任根，bootstrap
  owner 锁定后不能替换 proposal authority；迁移必须部署版本化 registry，与
  VerifierRegistry 的既有策略一致。真实 ChainRegistry NEF/测试工件已重生成，非法模式、
  零副作用拒绝、锁后 controller 替换和原 controller 保留均有 VM 回归，NeoHub 合约 VM
  全套 551/551 通过。scaffold 与 live deploy 现在都会执行该不可逆锁，并在声明生产部署
  完成前回读验证锁状态。
- 2026-07-15 settlement finality、崩溃安全回滚与治理锁：`Pending`/`Challengeable` 只记录
  已观察，不再触发 proof queue ack、forced-inclusion consumption、pending retirement 或工件
  清理；这些动作必须等待 L1 `Finalized`。`Reverted` canonical 尾部会把精确 artifact/proof
  隔离，原子恢复经过认证的 pre-tail state snapshot，并以崩溃幂等检查点完成后才允许同编号
  重提；完成检查点只进行键级原子删除，不再复制整个数据库；启动时逐个查询本地 artifact
  的 L1 状态并验证 proof manifest、连续 finality 与
  canonical root。两个内置 store 新增带条件的原子 `CompareExchangeBatch`，RocksDB 使用单次
  同步 WAL `WriteBatch`，关闭跨 wrapper 的 artifact/rollback 竞态。SettlementManager 生产接线
  绑定 GovernanceController 后执行不可逆 lock：hot owner 不能重接安全依赖或直接回滚；异常
  finalized-head 回滚必须匹配绑定 executing contract、达到 threshold、timelock 且只能消费一次
  的精确 proposal payload，从而阻止跨部署重放。
  live deploy 要求显式、互异且 threshold >= 2 的 M-of-N council，拒绝隐式 1-of-1。
- 2026-07-15 不可变链上创世信任锚与精确委员会密钥预检：ChainRegistry 两条准入路径都将
  非零 `genesisStateRoot` 与 91 字节 chain config 原子注册并永久禁止替换；Settlement 在提交
  和终局 batch 1 时都要求连接该根，首批终局前或首批回滚后也返回该根。off-chain profile
  固定并交叉验证同一个值，首个提交者或重启后的运维者都不能静默建立不同信任锚。sequencer
  NEP-6 预检从账户元数据提升为实际解密并验证派生公钥等于配置 validator；即使同一钱包中
  其他账户密码有效，只要委员会账户密文损坏或被替换也会 fail closed。VM、settlement 与 CLI
  回归覆盖缺失/零值/替换根、首批绑定与回退、profile 不匹配、CLI 必填参数和密文替换。
- 2026-07-15 结算连续性与生产持久化 fail-closed：在执行、DA 发布、工件提交和状态确认前
  拒绝缺失前序、区块断链或状态根断链；新增持久存储能力标记，`WireProduction` 拒绝易失
  witness/forced-event store；私网运维预检要求已审阅配置和二进制，并以三个显式 dry-run
  检查参数与部署一致性；runtime/plugin 只白名单暂存到仅当前用户可访问并在 `finally`
  删除的临时目录，钱包、节点数据、日志、任意 JSON、隐藏路径与链接不进入长期工件；
  sequencer dry-run 会实际解密委员会账户并要求派生公钥精确匹配配置 validator，
  格式错误、密文错配、无关或不支持的钱包文件均 fail closed。权限开放的审查上报保持 ABI，但只能携带零地址归因；governance
  必须独立复核已终局 dBFT 证据后，才能在单独的授权调用中指定 slash 目标。
  强制包含 fee token 固定为 Neo N3 原生 GAS，deploy/config/readiness/enqueue 全路径拒绝
  替代 NEP-17；enqueue 向经过 witness 的 transaction sender 收费并提交该身份，不再误用入口
  invocation script hash；consume 在只读 root 外调前预写重放标记并依赖 FAULT 原子回滚。新增 batch 0、
  genesis root、缺失前序、block/state 断链及前序 block overflow 的零副作用回归测试。
  CI 新增强制 ancestry gate：`external/neo` gitlink 必须已经发布到 `r3e-network/neo` 的
  `r3e/neo-n4-core`，并从硬编码 canonical R3E URL 获取分支，不信任 PR 可修改的 submodule
  `origin`；不能依赖仅存在于临时 feature branch 的 core commit。完整 38 项目 TRX
  盘点发现 2,591 项测试：2,587 通过、0 失败、4 项精确部署/native fixture 测试明确受环境门禁。
- 2026-07-14 原生 SP1 执行与原子状态交接：在现有 `neo-zkvm-guest` crate 内新增
  host-native `neo-zkvm-executor`，与 SP1 guest 共享精确 `neo-execution-core` 与 stateful
  NeoVM runtime；新增 Rust/C# `NEO4EXR1` golden、完整请求/语义/roots/gas/effects/
  post-state/public-input 绑定、完整快照 CAS 的 `IAtomicL2KeyValueStore.CompareExchangeAll`、state continuity 与
  contract-binding 校验，以及 SHA-256 锁定隔离副本的 `Sp1StatefulBatchExecutor` 和完整
  `Sp1SettlementExecutionStack`。流水线先持久化并重新读取不可变 proof artifact，再重放
  相同 native transition 并原子提交精确 post-state；重试和启动恢复均幂等，因此崩溃不能
  推进没有持久恢复记录的状态。非 ignored CI gate 会让 C# 调用 release Rust binary 执行
  bootstrapped Neo genesis 交易。N4 genesis V1 对未覆盖 native/syscall 与合约 descriptor
  增删替换仍 fail closed；同版本公网部署和独立审计仍是发布门槛。
- 2026-07-14 SP1 生产加固：terminal 与 recursive 真实 proof 变为 required CI job 的无条件
  步骤；prover queue 强制 `0700` 目录、`0600` 文件、16-GiB/64-task 背压，并且只有 durable
  L1 `SettlementFinalized` 后发布 hash-bound ack 才清理 content-addressed 证据，禁止 TTL。
  build script 还会从同一 ELF byte snapshot 推导 SHA-256/VK，写入 Cargo `OUT_DIR` 的只读
  verified copy 并仅嵌入该副本，消除共享 target 的校验/包含竞态。
- 2026-07-14 文档真值与发布归属：按设计、代码形态、集成、密码学强制、同版本部署证据和生产完备六个维度拆分阶段状态；统一为 26 个 NeoHub 项目、24 个生产部署步骤、38 个 .NET 测试工程、44 个 Foundry 测试及四套类型化 SDK，并以源树驱动测试防止再次漂移；补齐样例合约与安全报告的 R3E Network 归属，启用 GitHub 私密漏洞报告、Dependabot 安全修复、secret scanning 与 push protection，同时明确当前仍无生产 tag 或 release。
- 2026-07-14 P1-1：统一 `doc.md` §14.1、官方 N4 RpcServer adapter、`L2RpcMethods` 与四 SDK 的 10 方法 ABI；所有 u64 使用十进制 JSON string，补齐 bridged-asset 链绑定、proof identity、state-root 可选 batch 与 `getsecuritylabel`，并以共享 conformance、本地真实 Kestrel RpcServer 测试和同 ABI 的 Web Explorer 内联客户端门禁锁定。未声明公网 testnet 或部署证据。
- 2026-07-14 SDK 发布门禁：新增中英文四语言一致性指南、机器可读离线/真实环境报告要求与发布清单；TypeScript 发布包只包含构建后的 `dist`，不再携带源码目录。
- 2026-07-14 Operator 签名边界：新增 fail-closed `--signer-command`，以固定 account、verification script、canonical sign data、超时与 fee-witness 长度校验连接 HSM/KMS 或钱包适配器；补齐独立 sequencer、prover、batcher 进程的真实启动说明，未提供凭据时不声明链上广播证据。
- 2026-07-14 Batch 插件边界：补齐不可变 sink/input wiring、chain domain、metrics 重连、pending retry 顺序与 forced-inclusion durable nonce 过滤测试；null drain 在持久化前 fail closed，L1 消费仍严格推迟到 settlement finality。
- 2026-07-14 Gateway prover 绑定：补齐 proof-system 范围、production backend allowlist、取消、aggregate backend 与 canonical binding 的 fail-closed 测试。
- 2026-07-14 执行事务完整性：补齐 before-image 补偿成功与 commit/rollback 双失败聚合错误、overlay 原子操作和生命周期、canonical effect 字节相等性/哈希及畸形版本测试，并删除无调用的 event copy helper。
- 2026-07-14 治理法定人数恢复：新增 2-of-3 委员会丢失一个签名者后由其余两个成员完成 epoch 绑定、timelock 保护的完整轮换 VM 证据；明确无 owner 绕过，低于阈值时必须停止治理并走另行审计的紧急迁移；同步修正强制包含罚没文档，deadline 后已证明的审查不会被迟到消费抹除。
- 2026-07-14 原生 RISC-V 覆盖门禁：覆盖脚本会构建、复制并强制加载锁定的 `neo_riscv_host` 平台库，记录 SHA-256，缺失时直接失败；真实 ABI 门禁自动发现全部 `RealNative_` 测试并覆盖 Notify、复杂栈、运行时上下文、存储迭代、回滚与错误路径。
- 2026-07-14 Gateway 递归 SP1 与原子终局发布：新增独立 SP1 6.2.1 guest/host，严格校验 `NEO4GWP1` 请求、固定 170 字节 `NEO4GWR2` binding、排序承诺与根、编译期锁定 batch VK 的压缩子证明，并由 host 再验证终端 Groth16；崩溃恢复重新验证完整 marker，只清理 regular non-symlink orphan。新增 `SettlementManager.PublishGatewayGlobalRoot`，以精确 finalized batch references、O(log 4096) 双根重建、每链不可回退 watermark 和同交易 `MessageRouter` 调用闭合授权与最终化绑定。Phase 5 仅因独立审计与真实递归证明部署证据未完成而保持部分完成。
- 2026-07-14 Gateway 零消息根一致性：当 constituent 消息根树的规范结果确实为零时，Rust、.NET、SettlementManager 与 MessageRouter 统一接受已证明的零 `globalMessageRoot`；epoch proof-input 记录独立表示发布存在性，constituent、domain、VK 与 proof 校验保持不变。
- 2026-07-14 SP1 wrapper 供应链与 Apple Silicon 稳定性：独立固定 gnark wrapper 的不可变 amd64 manifest digest，Docker backend 缺少精确引用时在证明前 fail closed；Apple Silicon 使用 SP1 上游 `native-gnark` backend，避免不可靠的 amd64 仿真，同时私网脚本同时执行 batch terminal 与 recursive Gateway 两个真实证明门禁。
- 2026-07-14 外链入站 payout 闭环：L1 immutable adapter、RocksDB relay 与 L2 native `ApplyPayout` 形成 enqueue/prepare/credit/ack 的可恢复状态机；跨 EVM wire 的 foreign asset 全程使用 opaque network-order `ExternalAssetId`，scanner 与 L2 invocation 保持原始 20-byte 顺序，并以非对称地址向量防止误套 Neo `UInt160` 端序。

## 维护检查清单

- 英文源文件出现重大变更（安全修复、审计定案、生产完备性变化）且值得中文入口呈现时，
  在"中文摘要"顶部补充一条摘要；普通条目不强制。
- 英文源文件新增图表、SVG、Mermaid、流程图或架构图时，必须在 docs/zh/figures/ 下补齐同名中文图表。
- 英文源文件新增命令时，中文版本必须保留可复制命令，并说明 Windows / WSL2 前提。
- 英文源文件新增安全结论时，中文版本必须保留风险等级、影响范围、修复状态和验证证据。
- 英文源文件新增外部依赖或链上前提时，中文版本必须保留相同前提，不能把未验证的公网部署写成已完成。

## 同步状态

本文件已作为 `CHANGELOG.md` 的中文对应文件纳入仓库级本地化覆盖检查：单元测试
（`CurrentDocumentation_EveryEnglishMarkdownHasChineseCounterpart`）强制要求本文件继续存在，
但该检查只覆盖"存在"，不校验条目级同步 —— 这与上方重定后的维护规则一致，不是缺陷。
2026-08-28 至 2026-08-31 的重大条目已在本页重定时回填；更早的 2026-07 摘要条目照旧保留。
权威的安全结论与测试证据：英文 `CHANGELOG.md`、`docs/audit/`（及其 `docs/zh/audit/` 镜像）。
