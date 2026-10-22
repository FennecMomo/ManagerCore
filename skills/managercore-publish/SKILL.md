---
name: managercore-publish
description: 将当前项目、发行安装包、压缩包或应用访问地址发布到 ManagerCore。一次安装并保存连接后可直接调用，按稳定软件标识复用应用，处理版本与上传结果校验。
metadata:
  version: "1.1.0"
---

# 发布到 ManagerCore

首次使用时，读取站点公开清单 `GET /api/v1/browser/skills` 中 `name=managercore-publish` 的条目；将其下载 ZIP内的 `managercore-publish` 目录安装到当前 Agent的用户级技能目录，例如 Codex的 `$CODEX_HOME/skills` 或 `~/.codex/skills`。先核对清单的 ZIP `sha256` 和三个 `fileHashes`。把网页提示提供的 `{server,token}` 保存为本 Skill目录下的 `connection.json`；它长期有效，后续自动发现本 Skill，无需每次回网页复制或修改其他永久环境配置。

使用本目录的 [Python helper](scripts/publish.py)，默认读取旁边 Skill根目录的 `connection.json`；API和命令详见 [references/api.md](references/api.md)。连接配置保留在已安装 Skill中，不提交到项目仓库，也不输出实际 token。

- 每次新使用先运行 `python scripts/publish.py check-update`；首次没有连接可用 `check-update --server http://root.internal`，公开检查不需要 token。Skill版本只取本文件 frontmatter的 `metadata.version`，与服务端程序版本无关。
- `update_available` 表示本地版本较旧、缺版本/文件，或同版本文件哈希不符。下载返回的 `downloadUrl`，核对 ZIP和三个文件哈希后，在原安装目录仅覆盖 `SKILL.md`、`scripts/publish.py`、`references/api.md`，保留 `connection.json` 和其他自定义文件；重新读取 Skill并检查。不要重复安装多份；`local_newer` 保留本地较新版，不降级。缺 helper时直接按公开清单核对并更新这三个文件。
- `update_check_failed` 时说明暂时无法确认版本，可以继续用已有本地 Skill发布，不把检查失败说成已是最新版。helper只检查，不自行替换文件；普通发布命令不依赖额外检查网络请求。
- 用户说“上传项目”时，优先使用项目现有发行包；源码项目可按用户意图构建或把实际需要的内容打成 ZIP。复用既有构建约定，不擅自改版本；缺少必要的软件身份、版本或产物信息时再问。已有发布授权无需重复确认。
- 先 `list`，按稳定 `softwareKey` 或指定 softwareId选择应用；需要时 `create`。同一发布者和 key复用已有应用，不按显示名称猜测身份，也不覆盖已有资料。
- 本地文件使用 `publish --software-id ... --version ... --package ...`；网站或内网应用使用 `link --software-id ... --version ... --url http://intranet:8080`。
- 同版本同文件大小/哈希，或同版本同访问地址，直接复用；不同类型或内容冲突时说明原因，不自动换版本绕过。超时先查询历史恢复，不能把未确认结果报成成功。
- 报告应用、版本和可用地址。文件发布附带大小/SHA-256，需要完整下载核验时加 `--verify-download`；访问地址无需下载文件或计算哈希。
