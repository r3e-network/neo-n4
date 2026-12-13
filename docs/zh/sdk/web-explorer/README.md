# Neo N4 网页浏览器

部署时只需将 [index.html](../../../../sdk/web-explorer/index.html) 放到静态站点。页面内置 TypeScript SDK 和应用代码。已安装 Python 的 Windows 或 WSL2 环境可从仓库根目录运行以下命令，打开[本地浏览器](http://127.0.0.1:8080/)。如果系统将 Python 3 命名为 `python3`，相应替换命令名即可。

```bash
python -m http.server 8080 --bind 127.0.0.1 --directory sdk/web-explorer
```

## 连接节点

填写运行 `Neo.Plugins.L2Rpc` 的 L2 节点地址和已注册的链 ID。浏览器直接向该地址发送请求。跨域调用要求节点允许页面来源和 JSON POST 请求。HTTPS 页面应连接 HTTPS 节点。提款证明验算和剪贴板功能需要 HTTPS 或本机环境。无法自动复制时，可手动选中命令。

批次号和 nonce 均使用不带前导零的十进制整数，支持完整的无符号 64 位范围。修改连接设置会中止未完成的请求并清除旧结果。单次 RPC 请求超时为 30 秒。

## 批次查询

在 **Explore** 中输入批次号，或点 **Latest batch** 查看最新封装批次。已封装的批次可能仍在等待最终确认。节点不支持 `getlatestbatchnumber` 时可手动输入批次号。SDK 会先核对结构化字段和承诺字节，展开 **Batch fields and proof** 可查看详情。**Latest finalized root** 和 **Security label** 分别查询最新已确认状态根和安全标签。

## 桥接

- **Track a deposit** 使用存款事件中的 nonce 和来源链 ID，L1 的来源链 ID 为 0。页面先调用 `getsecuritylevel` 核对目标链。若 L2 尚无记录，需要另查 L1 执行回执。
- **Verify a withdrawal** 需要批次号和提款叶哈希，不能用交易哈希代替。页面在本地核对证明头、索引、路径和双 SHA-256 Merkle 根。可填入从同一链和批次的 L1 最终承诺中独立取得的提款根。省略时根只来自 L2。包含关系、最终性和是否已经兑付是三项独立检查。页面显示的最终性来自 L2 报告。模拟和领取步骤见[钱包集成](../../wallet-integration.md)。
- **Prepare a deposit command** 根据 L1 SharedBridge、资产和 L2 收款人的脚本哈希，以及以 L1 最小单位表示的金额生成 `neo-bridge` 命令。在装有 CLI 的终端中运行命令，取得未签名脚本。放入钱包前核对映射和签名范围。

## 测试网水龙头

在 **Faucet** 填入 L1 SharedBridge、L1 GAS 和 L2 收款人哈希。页面生成的两条 `neo-l2-faucet` 命令默认使用当前工作目录下已有的 `./faucet-journal`。请让两条命令使用运营方实际的同一份日志。先查状态，再按需运行 `drip`。CLI 会检查策略、记录获批申请并打印 1 GAS 存款脚本，不会自动广播。

一小时提醒按链、资产和收款人在本机浏览器单独保存。提醒无法读取运营方日志，也不能判定领取资格。生成或复制命令不会更改实际日志。

## 连续性审计

在 **Audit** 中填写起始批次和数量，每次检查 2 到 1,000 个连续批次。页面逐对核对前一批的后状态根与后一批的前状态根。批次缺失、字段不符或链路断开时立即停止。通过只说明指定范围内的状态根连续，不能证明执行正确或批次已最终确认。

## 维护静态文件

修改 `index.html` 中生成模块以外的 HTML 和 CSS。模块源码来自 `sdk/web-explorer/main.ts`、`sdk/web-explorer/explorer.ts` 和 `sdk/typescript/src/index.ts`。从仓库根目录运行以下命令，使用与 SDK 持续集成一致的 Node.js 和 npm 工具链。

```bash
cd sdk/typescript
npm ci
npm run explorer:sync
npm run explorer:check
npm test
```

提交源码时一同更新 HTML。持续集成会执行类型检查，核对生成内容与源码一致且无外部模块依赖，并运行 SDK 和页面逻辑测试。[英文原文](../../../../sdk/web-explorer/README.md)
