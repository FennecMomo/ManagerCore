# 一次安装，让 Agent直接发布项目

在网页“开发者后台”点击“安装发布 Skill / 复制安装提示词”，首次把提示交给本地 Agent。它会下载 Skill、安装到自己的用户级技能目录，并将 `{server,token}` 保存为已安装 Skill目录下的 `connection.json`。之后直接让 Agent“把当前项目发布到 ManagerCore”即可，不需要反复回网页复制。

Skill ZIP地址为 `GET /api/v1/browser/skills/managercore-publish/download`，包含 `managercore-publish/SKILL.md`、`scripts/publish.py` 和 `references/api.md`。Codex通常安装到 `$CODEX_HOME/skills/managercore-publish` 或 `~/.codex/skills/managercore-publish`；其他 Agent使用自己的用户级 skills目录。无需永久修改其他环境配置，更新 Skill时保留连接文件即可。

连接没有到期时间，退出网页、改密或重置密码都不会使其失效。它通过 Bearer标识发布者，不需要 Cookie/CSRF。连接文件保留在已安装 Skill目录，不放进项目仓库或输出实际 token。Agent所在电脑须能访问服务地址；内网站点使用本机或同网络内的 Agent。

“上传项目”会优先使用现有发行包；如果是源码项目，Agent可按用户意图构建，或将实际需要的内容打成本地ZIP后发布。它复用项目既有版本，不擅自加版本号；缺少必要的软件身份、版本或构建信息时再询问，已有发布授权不重复确认。

也可以发布应用访问地址，例如 `http://intranet:8080`。文件与访问地址都登记到应用的版本历史，目录中的访问地址直接打开站点；链接版本无需上传文件、下载页面或计算哈希。

helper默认读取自身 Skill根目录的连接，支持 `list / create / publish / link`，仅依赖 Python3.10+ 标准库；`--connection PATH` 与旧的 `--session PATH` 可选。文件同版本同哈希复用，链接同版本同URL复用，类型或内容不同则说明冲突。上传超时后查询恢复，未确认结果不会报成功。

命令和 API细节见仓库 [managercore-publish Skill](../skills/managercore-publish/SKILL.md) 及其 `references/api.md`。
