# ManagerCore 0.5.0

ManagerCore 是面向多个软件发布者的管理平台。账号、软件归属、导航和持久存储组成主框架，反馈是主框架中的一个模块。发布者通过网页注册、登录、登记软件，查看和处理自己软件收到的反馈；管理操作及反馈数据按账号隔离，目录应用资料与已上架安装包无需登录即可浏览和下载。

本版实现通用反馈 API、私有回执凭证、附件、分类/状态筛选、搜索、分页、接受/拒绝/完成和提交者关闭。首页“应用市场”以方块卡片展示市场可见应用；发布者在“软件分发”填写版本并上传安装包，所有访客均可下载。普通网页不探测本机安装状态；自动识别与更新需要后续本机客户端配合。本版不包含 GitHub 同步、评论或 ResourceManager 历史数据迁移。

## 本机启动

需要 .NET 10 SDK；发布后的 Windows x64 自包含程序不要求目标电脑安装 SDK。

```powershell
dotnet run --project .\ManagerCore.Server -- --data-dir "$env:LOCALAPPDATA\ManagerCore-Trial" --listen-address 127.0.0.1 --port 5088 --http-port 0
```

打开 [本机网页](http://127.0.0.1:5088)，默认进入公开应用目录。右上角“开发者后台”进入发布工作台，注册发布者账号后在“我的软件”登记软件。复制软件 ID，再使用网页接入说明或 [C# 示例](examples/FeedbackClient/Program.cs) 从软件中提交反馈。反馈用户不需要发布者的账号或密码。

默认数据目录为 `%ProgramData%\ManagerCore`，默认同时监听 `0.0.0.0:5088` 和 `0.0.0.0:80`；上面的试运行命令刻意指定独立资料和回环监听。完整数据包括 SQLite 数据库、反馈附件、packages 安装包和身份保护密钥，备份、搬迁和恢复须将整个目录一起处理。

## 打包与部署

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Publish.ps1
```

输出为 `dist\ManagerCore-win-x64` 和 `dist\ManagerCore-0.5.0-win-x64.zip`，包含 SHA-256 文件清单。安装和升级脚本需要管理员权限；本仓库的脚本和本机测试不表示已完成 Windows 服务、防火墙、重启或第二台电脑的现场验收。参见 [Windows 部署说明](docs/windows-deployment.md) 和 [验收清单](docs/acceptance.md)。

通用协议、错误码和凭证持久化要求见 [反馈 API](docs/feedback-api.md)。客户端示例用法见 [接入示例](examples/FeedbackClient/README.md)。

市场发布流程与接口见 [应用市场与软件分发](docs/distribution-api.md)。已有运行包占用时，可用 `scripts/Publish.ps1 -SideBySide` 生成独立版本目录，再停机切换。

## 首条反馈自动建档

在“用户反馈 → 快速接入 API”生成一个稳定软件标识对应的接入资料；客户端携带单软件接入凭据和每条反馈独立的回执 token 提交。首条有效反馈自动建立所属账号下的未上架项目，不必先登记软件、上传安装包或发布版本；后续按同一标识复用。原软件可选择关联，原 ID 接口继续兼容。接入资料无账号管理权限。

反馈页默认全部状态，列表展示正文摘要、版本、提交者、来源和附件数，详情使用充分宽度展示完整资料；1700px 以下屏幕改为上下布局。详情有“返回列表”入口。来源筛选仅列出实际支持的软件 ID / 自动建档两种方式。详细协议与 C# 示例见上面的反馈 API 文档。

## 公开目录与发布工作台

直接打开网站默认显示无需登录的应用目录；右上角“开发者后台”进入原发布工作台。未登录时显示登录/注册，有有效 Cookie 时直接进入软件分发；管理、反馈和历史接口保持账号隔离。登录 Cookie 保存 30 天，支持浏览器重启后继续使用，退出后清除当前浏览器 Cookie。登录页和工作台均可返回公开目录。

本机域名为 `root.internal`，目标地址为 `http://root.internal`。默认额外监听 80，原 5088 保留；`--http-port 0` 可关闭额外监听。域名需要 hosts 或局域网 DNS 配置，应用监听端口不会自动替整网配置 DNS。参见 [本机与局域网域名配置](docs/local-access.md)。

源码级DOM路由测试：先 `npm install --prefix .local/ui-tests happy-dom --no-audit --no-fund`，再 `node tools/Test-Catalog.mjs`；依赖仅装入已忽略的.local，测试不启动浏览器。


## Agent 上传 Skill

开发者后台提供“AI 上传 / 复制 Agent 提示词”：点击后弹出使用说明并尝试复制完整提示，提示中已写明本服务的 Skill 下载 API。将提示交给能访问该服务的 Agent，它会下载并读取 Skill，再从当前项目的实际发行产物完成软件建档、版本发布和校验。已有明确授权可直接执行；缺少软件标识、版本或产物时才补齐上下文。

Skill 为 [managercore-publish](skills/managercore-publish/SKILL.md)，包括 API 说明和只依赖 Python 标准库的流式上传脚本。公开下载路径为 `/api/v1/browser/skills/managercore-publish/download`，原文路径为 `/api/v1/browser/skills/managercore-publish/SKILL.md`。服务内嵌这三个文件，不需要运行时访问源码目录或全局安装 Skill。

复制提示会签发30分钟发布凭据，允许代表当前账号列出/登记软件和发布版本；不是单次或单软件授权，不包含密码或 Cookie。Agent API 与网页私有管理 API 分开，按软件归属检查。修改密码或本机重置密码可使已签发凭据失效；仅退出浏览器不会撤销它。上传会核对版本、大小和 SHA-256；同版本同内容复用，冲突不覆盖，超时先查询确认。使用与局域网访问说明见 [Agent 发布说明](docs/agent-publishing.md)。
