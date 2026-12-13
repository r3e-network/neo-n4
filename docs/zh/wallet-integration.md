# 钱包集成

存款和提款时，用 `neo-bridge` 生成 SharedBridge 调用脚本，再交给钱包审核。
`neo-bridge` 不签名，也不广播。注册链、部署映射和提交批次请参阅[运营方签名](#运营方签名)。

## 准备存款

下面的 Bash 示例假设可以直接运行 `neo-bridge`，变量取自你的部署环境。
从源码运行时，可用 `dotnet run --project tools/Neo.L2.Bridge.Cli -- withdraw --help`
查看提款参数。将 `withdraw` 换成其他子命令即可查看对应帮助。

合约、资产和账户均使用十六进制 `UInt160` 脚本哈希。`BRIDGE` 是 L1 上的
SharedBridge 哈希，`CHAIN_ID` 是注册时分配的 L2 链 ID。金额均以 L1 资产的
最小单位填写整数。将 SharedBridge 的 `getMapping` 返回的当前 50 字节映射
转为十六进制 `MAPPING_HEX`，即可离线预览准确的 L2 铸造量。省略 `--mapping`
会跳过这项检查。

```bash
neo-bridge deposit --bridge "$BRIDGE" --asset "$L1_ASSET" \
  --target-chain "$CHAIN_ID" --recipient "$L2_RECIPIENT" \
  --amount "$DEPOSIT_AMOUNT" --mapping "$MAPPING_HEX"
```

交易发送人就是存款人。请确认其签名范围覆盖 SharedBridge 和桥调用的资产合约。
核对映射和目标账户后，按[钱包审核](#钱包审核)操作。L1 交易成功后，从存款事件
中取得存款 nonce，到目标 L2 查询。来源链 ID `0` 表示 L1。

```bash
neo-bridge query-deposit --endpoint "$L2_RPC" --chain-id "$CHAIN_ID" \
  --source-chain 0 --nonce "$DEPOSIT_NONCE"
```

分别查看 `consumedOnL2` 和 `includedInBatch`。如果 L2 尚无记录，先核对 L1
交易回执，避免重复存款。

## 核对提款证明

从 L2 提款记录获取叶哈希和批次号。独立查询 L1 上该链、该批次已最终确认的
承诺，取得提款根 `WITHDRAWAL_ROOT`。叶哈希和提款根均使用十六进制 `UInt256`。

```bash
neo-bridge audit-withdrawal --endpoint "$L2_RPC" --chain-id "$CHAIN_ID" \
  --leaf "$LEAF" --batch "$BATCH" --withdrawal-root "$WITHDRAWAL_ROOT"
```

- 仅指定 `--leaf` 和连接参数时，命令只核对叶哈希和证明结构。没有根就无法确认包含关系。
- 指定 `--batch` 后，命令按 L2 批次根验证包含关系并报告批次状态。待确认批次也可能通过包含性验证。
- 指定 `--withdrawal-root` 后，命令按给定根验证证明。若同时指定 `--batch`，两个根必须一致。仅凭根无法确认批次已最终结算。

存款查询结果和证明字节中没有目标链 ID。查询存款或不指定批次审计提款时，
命令还会调用 `getsecuritylevel` 核对 L2 身份。

## 准备提款

发出提款的合约、发送人、L2 资产和提款 nonce 必须来自同一笔提款。
`L1_AMOUNT` 是换算精度后应在 L1 支付的金额。`L1_MAGIC` 填 N3 RPC 所属网络的
魔数，`CHAIN_ID` 填 L2 链 ID。

```bash
neo-bridge withdraw --bridge "$BRIDGE" --chain-id "$CHAIN_ID" --batch "$BATCH" \
  --emitting-contract "$EMITTER" --l2-sender "$L2_SENDER" --l2-asset "$L2_ASSET" \
  --withdrawal-nonce "$WITHDRAWAL_NONCE" --asset "$L1_ASSET" \
  --recipient "$L1_RECIPIENT" --amount "$L1_AMOUNT" --proof-endpoint "$L2_RPC" \
  --withdrawal-root "$WITHDRAWAL_ROOT" --l1-rpc "$L1_RPC" \
  --l1-expected-network "$L1_MAGIC"
```

命令要求 L2 RPC 报告批次为 `Finalized`，从提款字段重建叶哈希，核对整条
Merkle 路径和批次提款根，并从证明中读取叶索引。可以额外传入 `--leaf` 和
`--leaf-index`，传入的值必须一致。上面的示例还启用了两项可选检查。

1. `--withdrawal-root` 指定预期提款根。省略时，批次状态和根均来自 L2 RPC。
   签名前请将输出的根与 L1 已最终确认的承诺核对。
2. 同时传入 `--l1-rpc` 和 `--l1-expected-network` 后，命令通过 `getversion`
   核对网络，然后调用 `invokescript` 模拟执行即将输出的未签名脚本。返回的脚本
   必须相同，状态须为 `HALT` 且无异常。两项都省略时跳过模拟。证明有效的提款
   可能已经兑付，模拟后到实际执行前链上状态也可能变化。

## 钱包审核

1. 命令成功后，只复制最后一行十六进制脚本到支持调用脚本的钱包。核对解码后的
   方法、网络、桥合约、链 ID、资产、收款人、金额和费用。提款时还要核对批次与 nonce。
2. 若钱包无法显示预期调用，先核实脚本内容再签名。提交后保留交易哈希，重试前查验执行结果和事件。

| 退出码 | 处理方式 |
| --- | --- |
| 0 | 审核生成的脚本，或阅读查询和审计结果。 |
| 1 | 用子命令的 `--help` 核对参数。 |
| 2 | 核对记录、批次状态、叶哈希、路径和根。批次仍在确认时请等待。 |
| 3 | 查看 RPC 或模拟错误，核对节点、网络和既往兑付状态。 |

## 运营方签名

`neo-stack register-chain`、`deploy-bridge-adapter` 和 `submit-batch` 支持显式
`--broadcast` 广播。先审核计划。开发网可以用 `--wif-env` 指定环境变量名。
外部签名使用 `--signer-command`、`--signer-account`、`--signer-verification-script`
和 `--signer-placeholder-invocation-script`。部署双链映射时按链使用 `--l1-*`
和 `--l2-*` 前缀。参数与网络检查见[运营方签名协议](./operator-signer-command-protocol.md)
和[启动指南](./launching-an-l2.md)。

两种进程接口的返回格式不同。

| 调用方 | 适配器返回内容 |
| --- | --- |
| `neo-stack --signer-command` | Base64 字段 `invocationScript` 包含完整的见证调用脚本，序列化大小须与占位脚本一致。 |
| `Neo.L2.Settlement.Rpc` 中的 `HsmCliTransactionSigner` | JSON 中的 `success` 和 Base64 字段 `signature`，后者编码 64 字节原始 P-256 签名。失败时返回 `success: false` 和 `error`。 |

.NET HSM 客户端通过标准输入发送 `signData`（Base64）、`network` 和 `timestamp`
（Unix 秒），并在本地验签。应用还可以使用 `LocalKeyTransactionSigner` 或实现
`INeoTransactionSigner`。当前构建排除了 `AwsKmsTransactionSigner`，也未内置
Azure Key Vault 签名器。云服务可通过实现运营方签名协议的适配器接入。
