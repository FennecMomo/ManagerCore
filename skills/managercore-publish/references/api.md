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
python scripts/publish.py create --software-key com.example.myapp --name "My App" --description "软件简介"
python scripts/publish.py list --software-id SOFTWARE_UUID
python scripts/publish.py publish --software-id SOFTWARE_UUID --version 1.2.0 --package /absolute/path/MyApp.zip --verify-download
python scripts/publish.py link --software-id SOFTWARE_UUID --version 1.2.0 --url http://intranet:8080
python scripts/publish.py --connection /other/connection.json list
```

Agent须能访问所配置的站点；局域网服务使用本机或同网络的 Agent即可。helper不会自动安装软件运行依赖、变更网络设置或修改项目版本。

## HTTP 接口

以 `Authorization: Bearer token` 识别发布者，不需要 Cookie或CSRF。连接无到期与 security-stamp检查；服务仍按所属账号返回和修改软件。

| 方法/路径 | 输入与结果 |
| --- | --- |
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
