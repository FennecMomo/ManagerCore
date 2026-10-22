# 软件更新与增量分发（0.8.0）

更新分发属于 Distribution 模块，直接关联主框架的软件档案与版本，不依赖反馈模块。保留已有完整包上传和下载接口；访问地址版本仍直接访问网页，不生成文件补丁。

## 发布与生成

发布者仍上传完整目标包，服务端从已存版本生成补丁。这版节省客户端更新下载流量，不要求开发机安装编码工具。完整包保存成功即完成发布；后台依次处理持久化任务，不阻塞上传响应。首次发布没有基包时只提供完整包；自动为最近的两个同类型包版本准备增量，其他基版本可显式补建。

沿用 ResourceManager 的策略：固定 `xdelta3-3.2.1-lzma`，生成后用原基包还原，核对目标大小与 SHA-256；补丁必须小于目标完整包的 60% 才进入 ready。没有收益、文件损坏或工具失败时显示 skipped/failed，完整包继续可用。

任务状态为 `pending → building → ready / skipped / failed`。重启恢复未完成任务并清理临时文件；ready 文件丢失时客户端改走完整包，可显式重新生成。补丁位于持久数据目录 `deltas`，应与数据库、packages、附件、keys 一起备份。

## 开发者 API

网页用 Cookie，Agent 用长期连接的 Bearer，两种入口操作同一数据。其他账号的软件返回 404。

| 网页入口 | Agent 入口 | 行为 |
| --- | --- | --- |
| `GET /api/v1/distribution/software/{id}/deltas` | `GET /api/v1/agent/publish/software/{id}/deltas` | `{items:[...]}`，列出任务与实际状态 |
| `POST /api/v1/distribution/software/{id}/deltas` | `POST /api/v1/agent/publish/software/{id}/deltas` | JSON `{ "fromVersion":"1.0.0", "toVersion":"1.1.0" }`，补建或重试 |

两个版本必须是同软件的完整包，且基版本更低。相同版本对只保留一条任务；新排队或仍在处理返回 202，已经可用返回 200。202 仅表示排队。网络超时后查询列表确认，不能把结果不确定当作成功。

任务视图包含 `id,softwareId,fromReleaseId,toReleaseId,fromVersion,toVersion,algorithm,fromSha256,toSha256,toSize,patchSize,patchSha256,patchUrl,status,reason`。ready 才可下载；失败或不够小会说明 reason。网页“开发者后台 → 增量更新分发”可刷新状态、下载和重试。

## 客户端检查更新

客户端无需发布者密码或 Agent 凭据，对已上架软件调用：

```http
GET /api/v1/distribution/software/{softwareId}/updates?currentVersion=1.0.0&baseSha256=<实际旧发行文件SHA256>
```

`currentVersion` 必填，沿用平台三段/四段数字版本规则。`baseSha256` 可省略，提供时必须是实际基包的 64 位十六进制 SHA-256。仅凭版本号不会返回补丁。不存在或未上架返回 404，参数错误返回 400。

响应为 `{schema:1,softwareId,currentVersion,updateAvailable,latest,fullPackage,delta}`：

- `latest` 始终是数字最大的已发布版本，无版本时为 null。发行视图与已有分发 API 一致。
- 仅目标高于当前版本时 `updateAvailable=true`，相同或客户端更高时不降级，fullPackage/delta 均为 null。
- 最新为 package 时，fullPackage 提供目标完整包的版本、文件名、大小、SHA-256 和 downloadUrl。
- 最新为 link 时，latest 保留该访问地址，fullPackage/delta 均为 null，不选择一个更旧安装包替代。
- 仅基版本、实际基包哈希均匹配，且到最新目标的补丁 ready、文件存在时返回 delta。正在生成、缺文件或不匹配时 delta 为 null，完整包仍可用。每次仅一跳，不依赖中间补丁链。

delta 与上述任务视图相同，关键字段示意：

```json
{
  "fromVersion": "1.0.0", "toVersion": "1.1.0", "algorithm": "xdelta3-3.2.1-lzma",
  "fromSha256": "<基包SHA256>", "toSha256": "<目标SHA256>", "toSize": 1000000,
  "patchSize": 10000, "patchSha256": "<补丁SHA256>",
  "patchUrl": "/api/v1/distribution/deltas/<补丁ID>/download", "status": "ready"
}
```

完整包和补丁下载均支持 Range、ETag。下载后验证实际大小和 SHA-256，不能仅相信状态码或文件名。

## 客户端 SDK 与适配

匿名下载，不需要检出仓库：

- `GET /api/v1/browser/sdks/managercore-updates`：版本、算法、ZIP SHA-256、逐文件哈希。
- `GET /api/v1/browser/sdks/managercore-updates/download`：.NET 10 类库、控制台示例、固定 Windows x64 编解码工具与许可证。

可运行示例见 [UpdateClient](../examples/UpdateClient/README.md)，库源码见 [ManagerCore.Updates](../ManagerCore.Updates)。SDK 计算实际基包哈希后检查更新，优先下载并校验补丁，在单独临时文件重建并校验目标；差分失败自动下载完整包并返回回退原因，用户取消直接结束，不覆盖基包或正在运行的程序。

取得已校验的新包后，由各软件更新器退出、运行安装器或解压替换，再重启；应保留用户数据及必要回滚备份。服务端不会自动替所有应用完成运行中替换。

**基包是原始发行字节。** 单文件 EXE 可用实际 EXE；ZIP、7Z、MSI/MSIX 应保留原旧发行文件作为缓存，不能拿安装目录、重压 ZIP 或同名文件当基包。没有精确基包就下载完整包。打包时间、顺序和压缩设置影响补丁收益，应尽量保持产物稳定。

SDK 与服务端使用相同的固定 xdelta3 3.2.1，当前运行目标 Windows x64；不承诺任意旧 xdelta/VCDIFF 解码器兼容。其他平台可接入 fullPackage，或自行适配同一算法。工具来源、固定哈希与 Apache-2.0 许可随 SDK 分发。

Agent 后续发布命令和首次接入要求见 [发布 Skill](../skills/managercore-publish/SKILL.md) 与 [API 参考](../skills/managercore-publish/references/api.md)。
