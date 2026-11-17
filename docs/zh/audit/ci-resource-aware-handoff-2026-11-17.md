# CI 资源节约型验证交接清单——2026-11-17

## 1. 状态与范围

这是一份**只读证据交接清单**，不是 CI dispatch 计划、发布批准或部署记录。

- 本地代码验证基线：`da63de7b93460d1cce5e0750d713bf0d95b212fa`。
- 该基线的 `external/neo-riscv-vm`：`9bfc9fce847f7af69b06af71c69b05e92367af3e`。
- 准备本清单期间，没有 dispatch workflow，没有新增或修改调度，没有推送远程分支或标签，也没有部署。
- 对 workflow 文件的唯一后续修改，是把历史 352-byte／旧哈希函数说明校正为实际实现的 384-byte V2／`hash_public_inputs_v2` 说明；不改变 CI 行为。
- 后续文档提交不会追溯性地把上述基线变成干净、已审阅的发布候选。发布负责人选定实际发布 commit 后，必须单独记录。

现有本地证据仍位于[发布就绪缺口](../../audit/release-readiness-gaps-2026-11-16.md)和[发布就绪证据](../../audit/release-readiness-evidence-2026-11-16.json)的 `b1ForcedQueueClosure20261117` 对象中，包括最终 .NET **2991 通过／0 失败／3 跳过（2994）**、Rust 五包 **136 通过／0 失败**且 3 个 ignored 证明测试另行执行、终端证明 **2/2**、Gateway 递归证明 **1/1**，以及有限范围形式化自测 **91/91**。这些都是本地结果，不是 GitHub Actions 结果。

## 2. CI 资源约束

1. 不要为了给交接清单制造绿色结果而 dispatch `build`、`integration-tests`、`formal-model` 或 `sdk-conformance`。本文档不授权任何此类 dispatch。
2. 不新增 cron，不扩展证明矩阵，不启用自动重试，也不为同一 commit 和相同必需事件重复运行已经成功的任务。
3. 不把 `build-watcher-image` 当作验证捷径：其 dispatch 路径可能发布镜像，需要单独的运维授权。
4. 保留现有 workflow 与分支保护策略。特别是，`build.yml` 已有自己的 SP1 夜间调度；本清单既不新增也不删除它。修改该策略需要负责人单独审阅。
5. 资源约束不是门禁通过的证据。普通 push／PR 会有意跳过 `sp1-release-gates`；该跳过不得记录为终端或 Gateway 递归证明成功。
6. 只有 `headSha`、事件、workflow 版本、必需 job 和必需 step 均符合发布清单时，才能复用既有手工运行。夜间运行或其他 commit 的运行可作为技术信号，但不能自动关闭候选 commit 对应的发布门禁。
7. 如果没有合适的既有运行，保持项目开放，不自动排队补跑。未来任何昂贵证明运行都需要发布负责人在本清单之外另行明确决定。

## 3. 只读查询既有运行

以下命令只**查询或下载既有记录**，不会启动 workflow。它们需要 GitHub CLI 和相应读取权限；准备机器未安装 GitHub CLI，因此本轮没有执行这些命令。

```bash
export REPO=r3e-network/neo-n4
export CANDIDATE=da63de7b93460d1cce5e0750d713bf0d95b212fa
mkdir -p artifacts/ci-readonly-$CANDIDATE

gh run list -R "$REPO" \
  --commit "$CANDIDATE" \
  --limit 50 \
  --json databaseId,workflowName,event,headSha,status,conclusion,createdAt,updatedAt,url \
  > "artifacts/ci-readonly-$CANDIDATE/runs.json"
```

空结果表示**没有找到可复用运行**，既不表示失败，也不表示成功。不得根据本地测试总数推断 CI 状态。

对于从清单中选定的运行，先保存元数据，再按需下载产物：

```bash
export RUN_ID=<existing-run-database-id>
export RUN_DIR="artifacts/ci-readonly-$CANDIDATE/$RUN_ID"
mkdir -p "$RUN_DIR"

gh run view -R "$REPO" "$RUN_ID" \
  --json attempt,databaseId,workflowName,event,headSha,headBranch,status,conclusion,createdAt,startedAt,updatedAt,url,jobs \
  > "$RUN_DIR/run.json"
gh run view -R "$REPO" "$RUN_ID" --log > "$RUN_DIR/run.log"
sha256sum "$RUN_DIR/run.json" "$RUN_DIR/run.log" > "$RUN_DIR/SHA256SUMS"
```

只下载属于同一运行且审阅确实需要的产物：

```bash
gh run download -R "$REPO" "$RUN_ID" -D "$RUN_DIR/artifacts"
```

不要把仓库 secret、实时 fixture 内容、凭据或运营方密钥打印到证据目录。下载产物可能包含敏感运维数据，必须遵守仓库既有访问控制。

## 4. 证据审阅清单

考虑复用每个既有运行时，只记录以下内容，不启动新运行：

- [ ] `headSha` 与候选 commit 完全一致；保留 `databaseId`、`attempt`、`event`、URL 和时间戳。
- [ ] 记录 workflow 文件和直接子模块 commit。本地基线的直接 gitlink 为：`neo` `0a362a2bc7f3375c8f944c8bc4cf2d19edfff2d5`、`neo-devpack-dotnet` `82117c4799fde63e8c230e9e9696b66d794c6ed7`、`neo-riscv-vm` `9bfc9fce847f7af69b06af71c69b05e92367af3e`、`neo-vm-rs` `afc2de3401d437613b881f3482d052e59ebfb2ec`、`neo-zkvm` `a428ff964699e3979c13e6e50876cad16f64d9e2`。
- [ ] 声称满足 SP1 发布条件的运行，必须具有成功的 `SP1 workspace release`、`SP1 host real proof`、`SP1 gateway recursive proof` job；真实证明 step 本身必须成功完成，跳过、缺失、取消或过期均不接受。
- [ ] 同一相关运行与 commit 的 `SP1 compatibility and manual release proof gate`、`RISC-V guest blob freshness` 均成功。push／PR 上由发布 lane 跳过而产生的绿色 aggregate 不是发布证明证据。
- [ ] 终端日志明确包含 `prove_and_verify_real_zk_proof` 与 `verify_rejects_mismatched_public_input_hash`；Gateway 日志明确包含 `proves_and_host_verifies_real_recursive_gateway_groth16`。
- [ ] 复用 SDK 结果时同时保留离线和实时 JSON 摘要。实时报告必须显示四种语言均有非零 discovered／executed；缺少凭据或执行数为零仍为开放项。
- [ ] Integration 产物必须来自同一运行。可选 `run-load-test` step 当前只打印占位信息，不是性能、长稳或 DoS 验收证据。
- [ ] 由于 workflow 产物有保留期限，下载后及时记录文件与日志哈希。
- [ ] 失败或取消记录按原状态保留。本清单不隐含自动重试、rerun 或创建新候选。

## 5. 交接判定

| 项目 | 当前交接状态 |
| --- | --- |
| 本地 B-1 代码／协议修复 | 已按链接证据完成本地实现与验证 |
| 基线的 GitHub Actions run URL | 未收集；未请求远程运行 |
| G-5 候选 CI 关闭 | 开放 |
| 四语言实时 SDK 关闭 | 开放 |
| 部署演练与独立审计 | 开放 |
| 主网就绪 | 未建立 |

本清单有意到此停止：不安排昂贵 CI，不降低证明要求，也不把本地成功转换成发布批准。必需门禁若没有可接受的既有证据，就保持开放，等待负责人另行决定。
