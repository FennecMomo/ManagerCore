# ManagerCore 0.8.1

ManagerCore 是面向多个软件发布者的管理平台。账号、软件归属、导航和持久存储组成主框架，反馈是主框架中的一个模块。发布者通过网页注册、登录、登记软件，查看和处理自己软件收到的反馈；管理操作及反馈数据按账号隔离，目录应用资料与已上架安装包无需登录即可浏览和下载。

本版实现通用反馈 API、私有回执凭证、附件、分类/状态筛选、搜索、分页、接受/拒绝/完成和提交者关闭。首页“应用市场”以方块卡片展示市场可见应用；发布者在“开发者后台”填写版本，上传安装包或登记应用访问地址；访客可下载软件或直接打开网页应用。安装包新版本发布后，服务端自动准备增量包；提供客户端更新检查 API、优先增量及完整包回退的 .NET SDK 和示例。普通网页不探测本机安装状态，各软件需接入更新 SDK 才能完成本机更新。本版不包含 GitHub 同步、评论或 ResourceManager 历史数据迁移。

## 本机启动

需要 .NET 10 SDK；发布后的 Windows x64 自包含程序不要求目标电脑安装 SDK。

```powershell
dotnet run --project .\ManagerCore.Server -- --data-dir "$env:LOCALAPPDATA\ManagerCore-Trial" --listen-address 127.0.0.1 --port 5088 --http-port 0
```

打开 [本机网页](http://127.0.0.1:5088)，默认进入公开应用目录。右上角“开发者后台”进入发布工作台，注册发布者账号后在“我的软件”登记软件。复制软件 ID，再使用网页接入说明或 [C# 示例](examples/FeedbackClient/Program.cs) 从软件中提交反馈。反馈用户不需要发布者的账号或密码。

默认数据目录为 `%ProgramData%\ManagerCore`，默认同时监听 `0.0.0.0:5088` 和 `0.0.0.0:80`；上面的试运行命令刻意指定独立资料和回环监听。完整数据包括 SQLite 数据库、反馈附件、packages 安装包、deltas 增量包和身份保护密钥，备份、搬迁和恢复须将整个目录一起处理。

## 打包与部署

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Publish.ps1
```

输出为 `dist\ManagerCore-win-x64` 和 `dist\ManagerCore-0.8.1-win-x64.zip`，包含 SHA-256 文件清单及客户端更新 SDK。安装和升级脚本需要管理员权限。本机已于 2026-10-23 实际安装 Windows 服务并设置开机延迟自动启动，日常使用无需再手动运行 dist 内 EXE；电脑重启与第二台设备验证尚未执行。参见 [Windows 部署说明](docs/windows-deployment.md)、[验收记录](docs/acceptance.md) 和 [待测试清单](docs/pending-tests.md)。

通用协议、错误码和凭证持久化要求见 [反馈 API](docs/feedback-api.md)。客户端示例用法见 [接入示例](examples/FeedbackClient/README.md)。

市场发布流程与接口见 [应用市场与软件分发](docs/distribution-api.md)，增量协议与客户端接入见 [更新 API](docs/update-api.md)。已有运行包占用时，可用 `scripts/Publish.ps1 -SideBySide` 生成独立版本目录，再停机切换。

## 首条反馈自动建档

在“用户反馈 → 快速接入 API”生成一个稳定软件标识对应的接入资料；客户端携带单软件接入凭据和每条反馈独立的回执 token 提交。首条有效反馈自动建立所属账号下的未上架项目，不必先登记软件、上传安装包或发布版本；后续按同一标识复用。原软件可选择关联，原 ID 接口继续兼容。接入资料无账号管理权限。

反馈页默认全部状态，列表展示正文摘要、版本、提交者、来源和附件数，详情使用充分宽度展示完整资料；1700px 以下屏幕改为上下布局。详情有“返回列表”入口。来源筛选仅列出实际支持的软件 ID / 自动建档两种方式。详细协议与 C# 示例见上面的反馈 API 文档。

## 公开目录与发布工作台

直接打开网站默认显示无需登录的应用目录；右上角“开发者后台”进入原发布工作台。未登录时显示登录/注册，有有效 Cookie 时直接进入开发者后台；管理、反馈和历史接口保持账号隔离。登录 Cookie 保存 30 天，支持浏览器重启后继续使用，退出后清除当前浏览器 Cookie。登录页和工作台均可返回公开目录。

目录卡片随屏幕和内容自适应，窄屏使用单列；安装包提供“下载 / 另存为”，网站显示“进入网站”。网站和安装包可以同时存在：在软件资料设置独立网站地址，或由 Agent 使用 `website` / `publish --website-url` 登记实际内网 IP 与端口；变更网站地址不必新增版本。“我的软件 → 软件详情”集中展示软件资料和网站入口，通用反馈接入说明位于反馈模块。

本机域名为 `root.internal`，目标地址为 `http://root.internal`。默认额外监听 80，原 5088 保留；`--http-port 0` 可关闭额外监听。域名需要 hosts 或局域网 DNS 配置，应用监听端口不会自动替整网配置 DNS。参见 [本机与局域网域名配置](docs/local-access.md)。

源码级DOM路由测试：先 `npm install --prefix .local/ui-tests happy-dom --no-audit --no-fund`，再 `node tools/Test-Catalog.mjs`；依赖仅装入已忽略的.local，测试不启动浏览器。


## 安装并长期使用 Agent 发布 Skill

在开发者后台点击“安装发布 Skill / 复制安装提示词”，把提示交给本地 Agent。Agent会从本站下载 Skill ZIP，将其安装到自己的用户级技能目录，并保存 connection.json。只需安装一次，以后直接对 Agent说“上传这个项目”或“发布这个访问地址”，无需重新打开网页复制。

[managercore-publish](skills/managercore-publish/SKILL.md) 包含 API说明和 Python标准库脚本，默认读取安装目录的 connection.json。连接资料长期有效，服务重启、网页登录退出或修改密码后均继续使用。账号和软件归属保留，发布请求由本地保存的连接资料识别发布者。Skill下载接口为 `/api/v1/browser/skills/managercore-publish/download`，原文接口为 `/api/v1/browser/skills/managercore-publish/SKILL.md`。

内部使用流程已移除短期授权、定期重新复制、CSRF握手、IP/软件限流及额外安全响应头。版本唯一、文件大小/格式、完整性校验和失败清理继续作为数据处理规则。说明见 [Agent 发布](docs/agent-publishing.md)。


## 开发者个人资料

在开发者后台点击右上角账号或左下角账号入口，进入“账号设置”，可编辑昵称、个人简介、联系邮箱和个人网站，上传或移除头像。保存后立即更新后台账号栏；应用市场的发布者名称与头像同步使用最新资料。昵称留空时显示登录用户名，旧账号无需额外初始化即可使用；登录用户名保持原值。

支持PNG、JPEG、GIF、WebP头像，单张最多5 MiB。头像和资料保存在SQLite数据库中，沿用整个持久数据目录的备份和恢复。联系方式仅通过当前账号资料接口读取，市场提供发布者显示名称与头像。修改资料不影响软件归属、登录密码或已安装Agent的长期连接。

接口详见 [开发者资料API](docs/developer-profile.md)。


发布Skill使用独立的`metadata.version`，安装提示会先检查本机已有版本。Skill通过`check-update`比较服务端版本及三个维护文件的SHA-256：旧版、缺文件或同版本内容变化时更新，同版一致复用，本地较新不降级。更新保留`connection.json`和其他本地文件；服务端程序版本与Skill版本分别声明。详见 [Agent发布说明](docs/agent-publishing.md)。
