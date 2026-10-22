# ManagerCore 发布连接与 API

## 一次安装，后续直接调用

把 ZIP里的 `managercore-publish` 目录放入当前 Agent的用户级 skills目录。Codex通常为 `$CODEX_HOME/skills/managercore-publish` 或 `~/.codex/skills/managercore-publish`，其他 Agent使用它自己的技能目录。随后把网页提供的连接保存为该目录下的 `connection.json`：

```json
{"server":"http://root.internal","token":"网页提供的连接值"}
```

配置长期有效，没有到期时间；退出网页、修改或重置密码都不影响连接。后续不需要再次复制提示。连接文件随已安装 Skill保留，不提交到项目仓库，不输出实际 token。更新 Skill资源时保留已有 `connection.json`。

helper只依赖 Python3.10+ 标准库，默认从自身 Skill根目录读取配置，和工作目录无关。可用 `--connection PATH` 指向另一份连接；旧的 `--session PATH` 是同义别名，旧 JSON里的 `expiresUtc` 可省略或忽略，不要求特殊文件权限或临时目录。

以下命令从已安装 Skill目录执行，也可以将脚本换为绝对路径：

```text
python scripts/publish.py list
python scripts/publish.py check-update
python scripts/publish.py check-update --server http://root.internal
python scripts/publish.py create --software-key com.example.myapp --name "My App" --description "软件简介"
python scripts/publish.py list --software-id SOFTWARE_UUID
python scripts/publish.py publish --software-id SOFTWARE_UUID --version 1.2.0 --package /absolute/path/MyApp.zip --verify-download
python scripts/publish.py publish --software-id SOFTWARE_UUID --version 1.2.0 --package /absolute/path/MyApp.zip --delta-from 1.1.0
python scripts/publish.py publish --software-id SOFTWARE_UUID --version 1.2.0 --package /absolute/path/MyApp.zip --website-url http://192.168.1.50:8080/
python scripts/publish.py website SOFTWARE_UUID --url http://192.168.1.50:8080/
python scripts/publish.py website SOFTWARE_UUID --clear
python scripts/publish.py deltas SOFTWARE_UUID
python scripts/publish.py build-delta SOFTWARE_UUID --from-version 1.1.0 --to-version 1.2.0
python scripts/publish.py link --software-id SOFTWARE_UUID --version 1.2.0 --url http://intranet:8080
python scripts/publish.py --connection /other/connection.json list
```

Agent须能访问所配置的站点；局域网服务使用本机或同网络的 Agent即可。helper不会自动安装软件运行依赖、变更网络设置或修改项目版本。

## 版本检查与资源更新

每次新使用先运行 `check-update`。它匿名请求 `GET /api/v1/browser/skills`，不附 Bearer，也不要求连接文件内有 token；默认只读取 `connection.json` 的 server。首次尚无连接时用 `check-update --server URL`。`--server` 仅用于此命令，不能覆盖发布命令的连接站点；`--connection` / `--session` 仍可选择配置文件。检查不会修改连接或资源文件。

公开清单为 `{items:[{name,version,serverVersion,downloadPath,sha256,fileHashes}]}`。选择 `name=managercore-publish`，`version` 是 Skill独立的三段数字版本，唯一来源为 `SKILL.md` frontmatter的 `metadata.version`；`serverVersion` 是服务端版本，不参与比较。`sha256` 为下载 ZIP的SHA-256；`fileHashes` 分别为 `SKILL.md`、`scripts/publish.py`、`references/api.md` 的字节SHA-256。

helper返回 `localVersion,remoteVersion,status,needsUpdate,downloadUrl,reasons`，清单有效时还返回 `sha256,fileHashes` 供下载核验。数字逐段比较版本：

| status | 含义与处理 |
| --- | --- |
| `up_to_date` | 同版本且三个文件哈希一致，`needsUpdate=false` |
| `update_available` | 缺本地版本、版本较旧、维护文件缺失，或同版本文件哈希不符；`needsUpdate=true` |
| `local_newer` | 本地版本较新，`needsUpdate=false`；保留本地版，不降级 |
| `update_check_failed` | 站点不可达、清单无效或本地无法读取，退出码1且 `needsUpdate=null`；无法确认版本，可说明后继续使用本地发布功能 |

需要更新时，下载 `downloadUrl` 到临时位置，先核对 ZIP `sha256`，再核对解出的三个文件 `fileHashes`。在原用户级安装目录仅覆盖上述三个维护文件，保留 `connection.json` 和其他自定义文件，不另建重复安装。重新读取新 Skill并运行检查。缺 helper无法执行时，直接读取公开清单完成同样的比较和覆盖；本地缺版本视旧版。首次安装也核对清单与下载文件。helper不自动下载或自替换，普通 `list/create/publish/link` 不强制执行更新网络请求。

## HTTP 接口

以 `Authorization: Bearer token` 识别发布者，不需要 Cookie或CSRF。连接无到期与 security-stamp检查；服务仍按所属账号返回和修改软件。

| 方法/路径 | 输入与结果 |
| --- | --- |
| `GET /api/v1/browser/skills` | 匿名Skill版本、下载路径与ZIP/文件摘要清单 |
| `GET /api/v1/browser/skills/managercore-publish/download` | 匿名下载Skill ZIP；安装或更新前按清单校验 |
| `GET /api/v1/agent/publish/software` | `{items:[{id,name,description,softwareKey,websiteUrl,...}]}`；`websiteUrl` 为独立网站入口或null |
| `POST /api/v1/agent/publish/software` | JSON `{softwareKey,name,description?}`；201新建，200复用同一 owner/key，不覆盖资料 |
| `PUT /api/v1/agent/publish/software/{id}/website` | JSON `{url:"http://192.168.1.50:8080/"}` 更新入口；`{url:null}` 清除；仅所属发布者，不创建版本 |
| `GET /api/v1/agent/publish/software/{id}/releases` | `{items:[release]}`，仅所属发布者 |
| `POST /api/v1/agent/publish/software/{id}/releases` | multipart第一项 `version` 文本，第二项 `package` 文件；201返回 `id,version,size,sha256` |
| `POST /api/v1/agent/publish/software/{id}/links` | JSON `{version,url}`；201返回 `kind=link` 的release，并同步软件入口 |
| `GET /api/v1/agent/publish/software/{id}/deltas` | `{items:[delta]}`，查询当前发布者软件的差分生成状态 |
| `POST /api/v1/agent/publish/software/{id}/deltas` | JSON `{fromVersion,toVersion}`；202排队，200已有ready；失败后可用相同版本对显式重试 |
| `GET /api/v1/distribution/releases/{id}/download` | 已上架文件匿名下载；访问地址版本跳转到其URL |
| `GET /api/v1/distribution/software/{id}/updates?currentVersion=VERSION&baseSha256=HASH` | 匿名客户端更新资料，完整包与精确匹配的可选差分 |
| `GET /api/v1/browser/sdks/managercore-updates/download` | 匿名下载更新SDK源码和接入示例 |

release共有 `id,version,kind,url,downloadUrl,publishedUtc`。`kind=package` 还包含 `fileName,size,sha256`，url/downloadUrl为本站文件下载地址（兼容旧响应url为空）；`kind=link` 的url/downloadUrl为外部或内网访问地址，不使用size/hash做下载核验。

`softwareKey` 为持续复用的项目标识，3–100位字母、数字、点、下划线或连字符，首位为字母/数字，trim后转小写。名称1–100字，描述最多2000字。`create` 先查稳定key，已有记录直接复用；名称相同不代表同一个项目。

版本为三段或四段数字，每段最多9位；去前导零，第四段为0时省略，例如 `01.2.0.0` → `1.2.0`。包与访问地址共用软件/版本唯一约束，不能覆盖。

文件支持 `.exe .msi .msix .msixbundle .zip .7z`，非空且最多1 GiB，文件名最多180字且不能含路径或非法文件名字符。访问地址为绝对HTTP(S) URL，允许内网IP、域名和显式端口；URL登记本身不探测目标站点，不代表已验证部署可用。

## 网站入口与安装包共存

发布网站服务时，也登记用户可以打开的完整网页链接，例如 `http://192.168.1.50:8080/`。从本次明确的运行监听和实际访问地址取得IP/域名、协议、端口及必要路径，不猜机器IP或端口。`0.0.0.0` 和 `::` 仅为监听地址，helper拒绝将其登记为客户端入口；缺少实际访问地址时再问用户。已有网站发布授权无需重复确认；未部署或未验证可达就分别说明，源码或ZIP上传成功不代表网页入口已发布。

软件 `websiteUrl` 独立于版本，可与完整包同时展示。`website SOFTWARE_ID --url URL` 更新当前网站入口，`--clear` 清除；二者互斥且必须选择一个。此命令不创建版本，不更改安装包或已有历史。`list` 返回 `websiteUrl`，以 `GET /api/v1/agent/publish/software` 中该软件的资料核对结果。市场同时保留最新完整包与独立网站入口。

`publish ... --website-url URL` 在完整包确认后登记网站入口。同版本同字节直接复用安装包，再更新入口，不为补网址虚增版本。返回保留 `outcome,release,delta`，另含 `website`：`status=updated` 表示PUT后GET核对一致，`already_set` 表示当前值已一致而未重复PUT，`recovered` 表示PUT中断或服务端响应不确定后通过GET确认已保存。成功状态包含 `softwareId,websiteUrl`；这些状态只确认资料登记，不承诺目标网站可达。

PUT后会重新GET软件列表核对，不能只凭回执或网络中断假报成功。不确定结果只查询一次，不盲目重发PUT；未确认时明确报错。独立 `website` 命令失败退出码为1；完整包已确认的 `publish` 则保留发布成功，返回 `website.status=update_failed`、`requestedUrl` 和 `reason`。之后可用相同 `website` 命令补做，不重新上传或改版本。旧服务无网站接口时同样如实报告失败，不将缺失字段误当作已清除。

`link` 继续登记带版本的链接，新建成功时由服务端同步软件入口；同版本同URL直接复用，不重发POST，也不擅自覆盖后来独立修改的 `websiteUrl`。如需更新当前入口，明确使用 `website` 或 `--website-url`。

## 发布和恢复

文件上传前计算大小/SHA-256并查历史，同版本同字节直接成功；类型或内容不符则报冲突。上传使用标准库流式发送并再次核对哈希，内容变化时在结束boundary前中断。成功后查询历史，核对回执ID、版本、大小和哈希；`--verify-download` 可选匿名完整下载再核对。

访问地址发布前按规范化版本和URL查历史，同版本同URL直接成功，异类型或异URL冲突。发布后核对历史ID、类型、版本和URL，不下载目标页面，不计算大小/哈希。

POST超时、连接中断、409或5xx后，最多查询历史3次恢复，不自动重复POST；未确认就报告未确认，保留原版本和内容再查询。常见状态为400输入无效、401连接无效、404不可访问、409版本冲突、413包过大、507存储不可用。

## 服务端差分生成

发布者始终上传完整目标安装包，服务端保留完整包并默认在后台为最近较低版本、同包装的旧包生成差分。Agent不在本机生成或上传差分，也不需要自行安装 xdelta。手动排队的版本对必须属于同一软件且均为包版本，旧版本须低于目标版本。

`delta` 记录包含 `id,softwareId,fromReleaseId,toReleaseId,fromVersion,toVersion,algorithm,fromSha256,toSha256,toSize,patchSize,patchSha256,patchUrl,status,reason`。状态为 `pending/building/ready/skipped/failed`；只有 `ready` 可供客户端应用，`skipped` 和 `failed` 要保留原因。算法为 `xdelta3-3.2.1-lzma`，补丁必须小于目标完整包60%。版本与内容未改变时复用已完成的生成结果。

`publish` 保留原有 `outcome,softwareId,release,downloadVerified`，另外返回 `delta` 摘要。默认只查询一次目标包相关记录；`--delta-from` 会在完整包确认后排队指定版本对，目标包 `already_published` 时同样执行。摘要的 `status` 通常为生成状态，另有 `not_available`（尚无记录）、`unsupported`（旧服务404）或 `query_failed`（无法确认差分）。这些状态不抹掉已确认的完整包发布结果，也不意味着差分成功。

`deltas SOFTWARE_ID` 返回状态列表；`build-delta SOFTWARE_ID --from-version OLD --to-version NEW` 用于补做或重试已发布包之间的差分。排队超时或5xx/409后只查询一次版本对恢复，不重复POST，也不等待分钟级后台生成。收到 `pending/building` 就报告仍在生成，稍后由用户或Agent再次查询。排队POST返回404后会查询一次差分列表；列表存在时报告软件或版本对未找到，独立命令退出失败，完整包已确认的 `publish` 返回 `delta.query_failed`。仅差分查询也返回404时才报告 `unsupported`。

## 客户端接入

首次为有源码的应用接入 ManagerCore 更新时，按本次授权完成实际客户端的检查、下载、应用更新和完整包回退，优先使用匹配的增量，不以完整包上传成功代替接入。只要求发布现成包或访问地址时按请求发布，不额外修改源码或其他系统。实际接入时，用 `connection.json` 的 server 拼接 `/api/v1/browser/sdks/managercore-updates/download`，匿名下载并阅读SDK源码与示例；SDK项目为 `ManagerCore.Updates`，示例为 `examples/UpdateClient`。按应用技术栈引用源码或适配同一协议，使用SDK自带的指定差分工具，不假定用户电脑上任意旧版 xdelta 可兼容。下载SDK与客户端更新均不携带发布者token。

提供的C#项目目标为 `.NET 10`，命名空间为 `ManagerCore.Updates`，核心入口如下。`basePackagePath` 指向实际原始旧包，缺少时传null；`cacheDirectory` 使用应用自己的缓存目录。

```csharp
using ManagerCore.Updates;

using var http = new HttpClient();
var client = new UpdateClient(http);
var check = await client.CheckAsync(serverUri, softwareId, currentVersion,
    basePackagePath, cancellationToken);
if (!check.UpdateAvailable) return;
if (check.Latest?.Kind == "link")
{
    // 按宿主交互展示访问地址，不进入文件安装流程。
    return;
}
var prepared = await client.DownloadPreferredAsync(check, basePackagePath,
    cacheDirectory, cancellationToken);
// prepared.Path 已完成大小与哈希验证；由宿主执行退出、安装/替换和恢复。
// prepared.Method 为 delta/full/cache；FallbackReason 说明全包回退原因。
```

`examples/UpdateClient` 支持 `--server URL --software-id GUID --current-version X.Y.Z --base-file PATH [--cache-dir DIR]`，用于验证协议和准备缓存包。它不自动安装或替换正在运行的应用。其他运行时项目按同一协议适配，不为使用示例而强行改动项目的其他依赖。

客户端查询结果为 `{schema:1,softwareId,currentVersion,updateAvailable,latest,fullPackage,delta}`。`latest` 为最新ReleaseView；仅存在高于当前版本的安装包更新时，`fullPackage` 提供完整目标包，`delta` 仅在实际基包哈希、当前版本和已就绪记录精确匹配时提供。没有更高版本时 `fullPackage/delta` 均为null；最新发布为链接时这两者同样为null，转为访问链接，不能当安装包解析。

接入实际应用时保留以下行为：

- 从实际原始基包计算SHA-256传入 `baseSha256`，不以版本号或缓存记录代替当前文件哈希。EXE基准可为旧程序本体；ZIP、MSI等须保留原始旧发行文件，已解压目录或重打包内容不是同一个基包。缺少有效基包时仍可检查并下载完整包。
- 检查目标版本，优先选精确匹配的 `ready` 差分，核对算法、补丁大小/哈希、基包哈希和目标大小/哈希。将差分还原到临时文件，验证成功后才交给安装/替换流程；任何差分下载、工具或还原校验失败都改用完整包。完整包同样验证大小与SHA-256；用户取消不触发额外完整包下载。
- 按应用类型实现安装退出策略：停止占用文件的进程或让应用正常退出，再由独立安装器/更新进程切换成品。保留旧文件或可恢复安装包，失败时恢复；不要把示例下载完成当作用户应用已完成更新，也不要覆盖用户数据目录。
- 将成功取得的原始新包保存为后续更新的基包缓存，按软件身份、版本和内容哈希区分。复用现有更新UI与启动流程，显示检查/下载/应用进度，以及是否回退完整包的原因。

实际接入任务中，用实际应用验证检查、差分路径、基包不匹配时全包、损坏补丁回退、取消、重启后版本与文件一致。没有安装环境或运行权限时，交付本次授权范围内的接入代码与可复验步骤，并明确剩余验收边界；只要求发布现成包或访问地址的任务则以发布结果为准。
