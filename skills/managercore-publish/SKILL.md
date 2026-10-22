---
name: managercore-publish
description: 将项目安装包和网站访问地址发布到 ManagerCore，并为实际客户端接入检查、下载和完整包回退的增量更新。发布网站服务时登记明确的内网IP端口或域名链接；一次安装保存连接后可复用，处理软件身份、版本、发布结果与差分状态。
metadata:
  version: "1.2.1"
---

# 发布到 ManagerCore

首次使用时，读取站点公开清单 `GET /api/v1/browser/skills` 中 `name=managercore-publish` 的条目；将其下载 ZIP内的 `managercore-publish` 目录安装到当前 Agent的用户级技能目录，例如 Codex的 `$CODEX_HOME/skills` 或 `~/.codex/skills`。先核对清单的 ZIP `sha256` 和三个 `fileHashes`。把网页提示提供的 `{server,token}` 保存为本 Skill目录下的 `connection.json`；它长期有效，后续自动发现本 Skill，无需每次回网页复制或修改其他永久环境配置。

使用本目录的 [Python helper](scripts/publish.py)，默认读取旁边 Skill根目录的 `connection.json`；API和命令详见 [references/api.md](references/api.md)。连接配置保留在已安装 Skill中，不提交到项目仓库，也不输出实际 token。

- 每次新使用先运行 `python scripts/publish.py check-update`；首次没有连接可用 `check-update --server http://root.internal`，公开检查不需要 token。Skill版本只取本文件 frontmatter的 `metadata.version`，与服务端程序版本无关。
- `update_available` 表示本地版本较旧、缺版本/文件，或同版本文件哈希不符。下载返回的 `downloadUrl`，核对 ZIP和三个文件哈希后，在原安装目录仅覆盖 `SKILL.md`、`scripts/publish.py`、`references/api.md`，保留 `connection.json` 和其他自定义文件；重新读取 Skill并检查。不要重复安装多份；`local_newer` 保留本地较新版，不降级。缺 helper时直接按公开清单核对并更新这三个文件。
- `update_check_failed` 时说明暂时无法确认版本，可以继续用已有本地 Skill发布，不把检查失败说成已是最新版。helper只检查，不自行替换文件；普通发布命令不依赖额外检查网络请求。
- 用户说“上传项目”时，优先使用项目现有发行包；源码项目可按用户意图构建或把实际需要的内容打成 ZIP。复用既有构建约定，不擅自改版本；缺少必要的软件身份、版本或产物信息时再问。已有发布授权无需重复确认。
- 发布网站服务时，也要登记供用户打开的完整 HTTP(S) 网页链接，例如 `http://192.168.1.50:8080/` 或域名。已有网站发布授权无需再次确认；根据明确的运行监听和实际访问地址登记，不猜机器IP或端口，不把 `0.0.0.0`、`::` 监听地址当作访问地址。缺少必要信息时再问，未部署或未验证可达就如实说明；只有源码或ZIP不代表网站入口已经发布。
- 先 `list`，按稳定 `softwareKey` 或指定 softwareId选择应用；需要时 `create`。同一发布者和 key复用已有应用，不按显示名称猜测身份，也不覆盖已有资料。
- 网站入口是软件独立的 `websiteUrl`，可与完整包共存。用 `website SOFTWARE_ID --url http://192.168.1.50:8080/` 登记或更新，用 `--clear` 清除；随包发布时加 `publish ... --website-url URL`，同版本同包已存在也能补网址，不虚增版本。helper核对软件资料后才报告网址更新成功；完整包、网址和差分状态分别报告。需要发布有版本历史的链接时仍用 `link`；同版本同URL直接复用，不改当前独立入口，更新入口用 `website`。
- 首次为有源码的应用接入 ManagerCore 更新时，按本次授权完成实际客户端的检查、下载、应用更新和完整包回退，优先使用匹配的增量，不以“上传成功”代替客户端适配。读取 [API 与客户端接入说明](references/api.md#客户端接入)；从当前连接站点匿名下载 `/api/v1/browser/sdks/managercore-updates/download` 的 `ManagerCore.Updates` SDK源码和 `examples/UpdateClient`，按项目技术栈接入，并沿用其中内嵌的指定差分工具。已有更新系统则适配它的协议和安装退出流程，不另造重复更新入口。只要求发布现成包或访问地址时按请求发布，不额外修改源码或其他系统。
- 本地文件仍用 `publish --software-id ... --version ... --package ...` 上传完整目标包；服务端后台选择最近较低版本的同包装旧包生成差分，Agent本机不需要安装 xdelta。helper发布确认后返回 `delta` 状态，不等待后台生成，也不把 `pending/building` 报成可用差分。
- 需要指定旧版本或补做差分时，用 `publish ... --delta-from OLD_VERSION`，或 `build-delta SOFTWARE_ID --from-version OLD --to-version NEW`；同内容目标包已存在也能排队。`deltas SOFTWARE_ID` 查询 `pending/building/ready/skipped/failed` 及原因，失败可显式重试。旧站点不支持差分时返回 `unsupported`，完整包发布仍有效。访问地址继续用 `link --software-id ... --version ... --url http://intranet:8080`，不参与二进制差分。
- 同版本同文件大小/哈希，或同版本同访问地址，直接复用；不同类型或内容冲突时说明原因，不自动换版本绕过。超时先查询历史恢复，不能把未确认结果报成成功。
- 客户端按原始基包的 SHA-256 和版本精确请求更新；文件哈希是判定依据。EXE可使用未被修改的旧程序，ZIP/MSI等必须缓存原始旧发行文件，不能拿安装目录替代。只应用 `ready`、算法为 `xdelta3-3.2.1-lzma` 且补丁小于完整包60%的差分；还原到临时文件并核对目标大小/哈希，失败回退完整包，用户取消直接结束。按实际应用实现退出、安装/替换与恢复，不覆盖用户资料。
- 报告应用、版本、可用地址和差分实际状态。文件发布附带大小/SHA-256，需要完整下载核验时加 `--verify-download`；访问地址无需下载文件或计算哈希。区分“完整包已发布”“差分已就绪”“客户端已接入/验收”，并如实说明尚未完成的运行环境验证。
