---
name: managercore-publish
description: 将当前项目、发行安装包、压缩包或应用访问地址发布到 ManagerCore。一次安装并保存连接后可直接调用，按稳定软件标识复用应用，处理版本与上传结果校验。
---

# 发布到 ManagerCore

首次使用时，将下载 ZIP内的整个 `managercore-publish` 目录安装到当前 Agent的用户级技能目录，例如 Codex的 `$CODEX_HOME/skills` 或 `~/.codex/skills`。把网页提示提供的 `{server,token}` 保存为本 Skill目录下的 `connection.json`；它长期有效，后续自动发现并直接调用本 Skill，无需每次回网页复制。不需要修改其他永久环境配置。

使用本目录的 [Python helper](scripts/publish.py)，默认读取旁边 Skill根目录的 `connection.json`；API和命令详见 [references/api.md](references/api.md)。连接配置保留在已安装 Skill中，不提交到项目仓库，也不输出实际 token。

- 用户说“上传项目”时，优先使用项目现有发行包；源码项目可按用户意图构建或把实际需要的内容打成 ZIP。复用既有构建约定，不擅自改版本；缺少必要的软件身份、版本或产物信息时再问。已有发布授权无需重复确认。
- 先 `list`，按稳定 `softwareKey` 或指定 softwareId选择应用；需要时 `create`。同一发布者和 key复用已有应用，不按显示名称猜测身份，也不覆盖已有资料。
- 本地文件使用 `publish --software-id ... --version ... --package ...`；网站或内网应用使用 `link --software-id ... --version ... --url http://intranet:8080`。
- 同版本同文件大小/哈希，或同版本同访问地址，直接复用；不同类型或内容冲突时说明原因，不自动换版本绕过。超时先查询历史恢复，不能把未确认结果报成成功。
- 报告应用、版本和可用地址。文件发布附带大小/SHA-256，需要完整下载核验时加 `--verify-download`；访问地址无需下载文件或计算哈希。
