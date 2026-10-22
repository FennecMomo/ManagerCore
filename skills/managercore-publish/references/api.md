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
| `GET /api/v1/agent/publish/software` | `{items:[{id,name,description,softwareKey,...}]}` |
| `POST /api/v1/agent/publish/software` | JSON `{softwareKey,name,description?}`；201新建，200复用同一 owner/key，不覆盖资料 |
| `GET /api/v1/agent/publish/software/{id}/releases` | `{items:[release]}`，仅所属发布者 |
| `POST /api/v1/agent/publish/software/{id}/releases` | multipart第一项 `version` 文本，第二项 `package` 文件；201返回 `id,version,size,sha256` |
| `POST /api/v1/agent/publish/software/{id}/links` | JSON `{version,url}`；201返回 `kind=link` 的release |
| `GET /api/v1/distribution/releases/{id}/download` | 已上架文件匿名下载；访问地址版本跳转到其URL |

release共有 `id,version,kind,url,downloadUrl,publishedUtc`。`kind=package` 还包含 `fileName,size,sha256`，url/downloadUrl为本站文件下载地址（兼容旧响应url为空）；`kind=link` 的url/downloadUrl为外部或内网访问地址，不使用size/hash做下载核验。

`softwareKey` 为持续复用的项目标识，3–100位字母、数字、点、下划线或连字符，首位为字母/数字，trim后转小写。名称1–100字，描述最多2000字。`create` 先查稳定key，已有记录直接复用；名称相同不代表同一个项目。

版本为三段或四段数字，每段最多9位；去前导零，第四段为0时省略，例如 `01.2.0.0` → `1.2.0`。包与访问地址共用软件/版本唯一约束，不能覆盖。

文件支持 `.exe .msi .msix .msixbundle .zip .7z`，非空且最多1 GiB，文件名最多180字且不能含路径或非法文件名字符。访问地址为绝对HTTP(S) URL，允许内网站点和显式端口；只登记地址，不要求 Agent或服务器先探测目标站点。

## 发布和恢复

文件上传前计算大小/SHA-256并查历史，同版本同字节直接成功；类型或内容不符则报冲突。上传使用标准库流式发送并再次核对哈希，内容变化时在结束boundary前中断。成功后查询历史，核对回执ID、版本、大小和哈希；`--verify-download` 可选匿名完整下载再核对。

访问地址发布前按规范化版本和URL查历史，同版本同URL直接成功，异类型或异URL冲突。发布后核对历史ID、类型、版本和URL，不下载目标页面，不计算大小/哈希。

POST超时、连接中断、409或5xx后，最多查询历史3次恢复，不自动重复POST；未确认就报告未确认，保留原版本和内容再查询。常见状态为400输入无效、401连接无效、404不可访问、409版本冲突、413包过大、507存储不可用。
