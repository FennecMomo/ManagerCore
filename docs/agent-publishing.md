# 一次安装，让 Agent直接发布项目

在网页“开发者后台”点击“安装发布 Skill / 复制安装提示词”，首次把提示交给本地 Agent。它会下载 Skill、安装到自己的用户级技能目录，并将 `{server,token}` 保存为已安装 Skill目录下的 `connection.json`。之后直接让 Agent“把当前项目发布到 ManagerCore”即可，不需要反复回网页复制。

Skill ZIP地址为 `GET /api/v1/browser/skills/managercore-publish/download`，包含 `managercore-publish/SKILL.md`、`scripts/publish.py` 和 `references/api.md`。Codex通常安装到 `$CODEX_HOME/skills/managercore-publish` 或 `~/.codex/skills/managercore-publish`；其他 Agent使用自己的用户级 skills目录。无需永久修改其他环境配置。

Skill有自己的版本，唯一版本源为 `SKILL.md` frontmatter的 `metadata.version`，不随服务端程序版本比较。安装前和每次新使用时，Agent读取匿名清单 `GET /api/v1/browser/skills`；已安装时可运行 `python scripts/publish.py check-update`，首次还没有连接可用 `check-update --server http://root.internal`。检查不要求 token，不附 Bearer，不改变连接。

清单的 `items` 中，`name=managercore-publish` 条目提供 `version,downloadPath,sha256,fileHashes`。helper按数字逐段比较版本，并核对三个维护文件的摘要：缺版本视旧版，版本旧、文件缺失或同版本哈希不符返回 `update_available`；版本和摘要一致为 `up_to_date`；本地较新为 `local_newer`，保留本地版不降级。返回还含 `localVersion,remoteVersion,needsUpdate,downloadUrl,reasons`，供 Agent说明结果。

更新时先下载ZIP并核对整包 `sha256` 和解出的三个 `fileHashes`，只在原安装目录覆盖 `SKILL.md`、`scripts/publish.py`、`references/api.md`，保留 `connection.json` 和其他自定义文件，随后重新读取Skill和检查。不要重复安装多份。helper只检查，不自动替换自身。站点暂时不可达或清单不完整会明确返回 `update_check_failed`；Agent应说明无法确认版本，可以继续用本地发布，不声称已是最新版。普通发布命令本身不额外依赖更新请求。

连接没有到期时间，退出网页、改密或重置密码都不会使其失效。它通过 Bearer标识发布者，不需要 Cookie/CSRF。连接文件保留在已安装 Skill目录，不放进项目仓库或输出实际 token。Agent所在电脑须能访问服务地址；内网站点使用本机或同网络内的 Agent。

“上传项目”会优先使用现有发行包；如果是源码项目，Agent可按用户意图构建，或将实际需要的内容打成本地ZIP后发布。它复用项目既有版本，不擅自加版本号；缺少必要的软件身份、版本或构建信息时再询问，已有发布授权不重复确认。

也可以发布应用访问地址，例如 `http://intranet:8080`。文件与访问地址都登记到应用的版本历史，目录中的访问地址直接打开站点；链接版本无需上传文件、下载页面或计算哈希。

helper默认读取自身 Skill根目录的连接，支持 `check-update / list / create / publish / link`，仅依赖 Python3.10+ 标准库；`--connection PATH` 与旧的 `--session PATH` 可选。`--server` 仅适用于首次或指定站点的更新检查，不能改写其他发布命令的站点。文件同版本同哈希复用，链接同版本同URL复用，类型或内容不同则说明冲突。上传超时后查询恢复，未确认结果不会报成功。

命令和 API细节见仓库 [managercore-publish Skill](../skills/managercore-publish/SKILL.md) 及其 `references/api.md`。
