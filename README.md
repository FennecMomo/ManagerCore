# ManagerCore 0.1.1

ManagerCore 是面向多个软件发布者的管理平台。账号、软件归属、导航和持久存储组成主框架，反馈是主框架中的一个模块。发布者通过网页注册、登录、登记软件，查看和处理自己软件收到的反馈；不同账号的数据由服务端隔离。

本版实现通用反馈 API、私有回执凭证、附件、分类/状态筛选、搜索、分页、接受/拒绝/完成和提交者关闭。网页已为“软件分发”保留入口，但发行版本、安装包分发和自动更新 API 尚未启用。本版不包含 GitHub 同步、评论或 ResourceManager 历史数据迁移。

## 本机启动

需要 .NET 10 SDK；发布后的 Windows x64 自包含程序不要求目标电脑安装 SDK。

```powershell
dotnet run --project .\ManagerCore.Server -- --data-dir "$env:LOCALAPPDATA\ManagerCore-Trial" --listen-address 127.0.0.1 --port 5088
```

打开 [本机网页](http://127.0.0.1:5088)，注册发布者账号后在“我的软件”登记软件。复制软件 ID，再使用网页接入说明或 [C# 示例](examples/FeedbackClient/Program.cs) 从软件中提交反馈。反馈用户不需要发布者的账号或密码。

默认数据目录为 `%ProgramData%\ManagerCore`，默认监听 `0.0.0.0:5088`；上面的试运行命令刻意指定独立资料和回环监听。完整数据包括 SQLite 数据库、附件和身份保护密钥，备份、搬迁和恢复须将整个目录一起处理。

## 打包与部署

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Publish.ps1
```

输出为 `dist\ManagerCore-win-x64` 和 `dist\ManagerCore-0.1.1-win-x64.zip`，包含 SHA-256 文件清单。安装和升级脚本需要管理员权限；本仓库的脚本和本机测试不表示已完成 Windows 服务、防火墙、重启或第二台电脑的现场验收。参见 [Windows 部署说明](docs/windows-deployment.md) 和 [验收清单](docs/acceptance.md)。

通用协议、错误码和凭证持久化要求见 [反馈 API](docs/feedback-api.md)。客户端示例用法见 [接入示例](examples/FeedbackClient/README.md)。
