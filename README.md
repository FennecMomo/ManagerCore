# ManagerCore 0.3.0

ManagerCore 是面向多个软件发布者的管理平台。账号、软件归属、导航和持久存储组成主框架，反馈是主框架中的一个模块。发布者通过网页注册、登录、登记软件，查看和处理自己软件收到的反馈；管理操作及反馈数据按账号隔离，市场应用资料与已发布安装包向所有登录用户共享。

本版实现通用反馈 API、私有回执凭证、附件、分类/状态筛选、搜索、分页、接受/拒绝/完成和提交者关闭。首页“应用市场”以方块卡片展示市场可见应用；发布者在“软件分发”填写版本并上传安装包，所有登录用户均可下载。普通网页不探测本机安装状态；自动识别与更新需要后续本机客户端配合。本版不包含 GitHub 同步、评论或 ResourceManager 历史数据迁移。

## 本机启动

需要 .NET 10 SDK；发布后的 Windows x64 自包含程序不要求目标电脑安装 SDK。

```powershell
dotnet run --project .\ManagerCore.Server -- --data-dir "$env:LOCALAPPDATA\ManagerCore-Trial" --listen-address 127.0.0.1 --port 5088
```

打开 [本机网页](http://127.0.0.1:5088)，注册发布者账号后在“我的软件”登记软件。复制软件 ID，再使用网页接入说明或 [C# 示例](examples/FeedbackClient/Program.cs) 从软件中提交反馈。反馈用户不需要发布者的账号或密码。

默认数据目录为 `%ProgramData%\ManagerCore`，默认监听 `0.0.0.0:5088`；上面的试运行命令刻意指定独立资料和回环监听。完整数据包括 SQLite 数据库、反馈附件、packages 安装包和身份保护密钥，备份、搬迁和恢复须将整个目录一起处理。

## 打包与部署

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Publish.ps1
```

输出为 `dist\ManagerCore-win-x64` 和 `dist\ManagerCore-0.3.0-win-x64.zip`，包含 SHA-256 文件清单。安装和升级脚本需要管理员权限；本仓库的脚本和本机测试不表示已完成 Windows 服务、防火墙、重启或第二台电脑的现场验收。参见 [Windows 部署说明](docs/windows-deployment.md) 和 [验收清单](docs/acceptance.md)。

通用协议、错误码和凭证持久化要求见 [反馈 API](docs/feedback-api.md)。客户端示例用法见 [接入示例](examples/FeedbackClient/README.md)。

市场发布流程与接口见 [应用市场与软件分发](docs/distribution-api.md)。已有运行包占用时，可用 `scripts/Publish.ps1 -SideBySide` 生成独立版本目录，再停机切换。

## 首条反馈自动建档

在“用户反馈 → 快速接入 API”生成一个稳定软件标识对应的接入资料；客户端携带单软件接入凭据和每条反馈独立的回执 token 提交。首条有效反馈自动建立所属账号下的未上架项目，不必先登记软件、上传安装包或发布版本；后续按同一标识复用。原软件可选择关联，原 ID 接口继续兼容。接入资料无账号管理权限。

反馈页默认全部状态，列表展示正文摘要、版本、提交者、来源和附件数，详情使用充分宽度展示完整资料；1700px 以下屏幕改为上下布局。详情有“返回列表”入口。来源筛选仅列出实际支持的软件 ID / 自动建档两种方式。详细协议与 C# 示例见上面的反馈 API 文档。
