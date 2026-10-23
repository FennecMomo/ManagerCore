# Windows 部署、升级与恢复

ManagerCore 0.8.1 提供 Windows x64 自包含包和 Windows PowerShell 5.1 脚本。固定服务名为 `ManagerCore`，固定程序目录 `%ProgramFiles%\ManagerCore`，默认数据目录 `%ProgramData%\ManagerCore`，默认端口 `5088`。服务使用 `NT AUTHORITY\LocalService`，延迟自动启动；入站防火墙仅允许 Private 网络的 LocalSubnet 来源。实际服务注册与重启后的启动结果分别记录。

## 本机部署记录（2026-10-23）

此前仅从 `E:\etc\ManagerCore\dist\ManagerCore-win-x64` 普通后台启动，没有注册服务，因而不能随系统开机恢复。本次已使用现有 0.8.1 运行包实际安装 `ManagerCore` Windows 服务，并确认 `Running`、`StartMode=Auto`、`DelayedAutoStart=1`。服务以 `LocalService` 运行，程序路径为 `C:\Program Files\ManagerCore\ManagerCore.Server.exe`，继续使用原数据目录 `C:\ProgramData\ManagerCore`，监听 80 和 5088。

安装前已完整备份原程序与数据到 `E:\etc\ManagerCore\.local\backups\before-service-install-20261023-110102`，保留原身份密钥；没有创建新数据库替代旧数据。必要冒烟已确认 `http://root.internal` 首页、ready 0.8.1、公开目录和既有 Agent 连接可用。后续日常运行由 Windows 服务负责，无需再手动运行 dist 内 EXE；升级同样使用本文件的服务安装流程。

本次未重启电脑，不能将开机启动效果列为已验证；待安排内容见 [待测试清单](pending-tests.md)。

## 发布包

在源代码目录执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Publish.ps1 -Version 0.8.1
```

输出目录 `dist\ManagerCore-win-x64`，ZIP 为 `dist\ManagerCore-0.8.1-win-x64.zip`。包内 `ManagerCore.package.json` 记录产品名、版本、全部文件大小和 SHA-256。安装脚本逐项校验，拒绝包内未列出的文件、越界路径和重解析点。发布脚本覆盖旧输出前也校验包标记；无标记的非空输出需要人工检查后另行移动，不能盲删。

## 安装或升级

先解压 ZIP，在**管理员 PowerShell**中调用解压包内的脚本，将 `PackagePath` 指向解压后直接包含 `ManagerCore.Server.exe` 和包清单的目录：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File 'C:\Packages\ManagerCore\scripts\Install-Service.ps1' -PackagePath 'C:\Packages\ManagerCore' -DataDirectory 'C:\ProgramData\ManagerCore' -Port 5088 -ListenAddress 0.0.0.0
```

初次安装不预置默认账号或密码；启动后通过网页注册发布者账号，每个账号只能管理自己登记的软件。安装脚本拒绝无标记的非空程序/数据目录，不覆盖其他服务，不改动其他防火墙规则，不接受根目录、UNC、重解析点或相互包含的包/程序/数据目录。`DataDirectory` 在升级时必须与已有安装一致。

升级执行同一命令。脚本先停止此服务，将现有**完整程序与完整数据**备份到 `%ProgramData%\ManagerCoreBackups\时间-唯一编号`，保留原配置和数据，再替换属于此包的程序文件。它以 LocalService 身份创建/更新服务，授予程序读取执行权限与专用数据目录修改权限，设置防火墙并启动。只有服务处于 Running、监听端口所属 PID与服务一致、`/health/ready` 返回预期版本且延迟启动设置核对通过，才输出 `SERVICE_READY`。这证明本机启动成功，第二台设备可用和重启后可用仍需单独测试。

失败会报告备份位置并尽量将服务留在停止状态；不要自行用旧程序打开新数据库。完整数据目录包含数据库及其 SQLite sidecar、头像与个人资料、附件、密钥和凭证保护资料；不能仅复制数据库主文件或仅换回旧 EXE。

## 配置与普通启动

```powershell
& 'C:\Program Files\ManagerCore\ManagerCore.Server.exe' --version
& 'C:\Program Files\ManagerCore\ManagerCore.Server.exe' --data-dir 'D:\ManagerCoreData' --listen-address 127.0.0.1 --port 5088
Start-Service ManagerCore
Stop-Service ManagerCore
Get-Service ManagerCore
Invoke-RestMethod http://127.0.0.1:5088/health/ready
```

前台模式启动前先停止同一资料的服务，结束前台进程后再恢复服务，避免并发访问数据库。回环测试只绑定 `127.0.0.1`；局域网部署通常绑定 `0.0.0.0`。电脑须保持开机且不休眠，在 Private 网络下由第二台电脑访问 `http://服务机IP:5088`。Public 网络不会被本脚本开放。

应用配置支持 `appsettings.json` 的 `ManagerCore` 节，以及环境变量 `ManagerCore__DataDirectory`、`ManagerCore__ListenAddress`、`ManagerCore__Port`。0.6.0内部版本已移除IP和软件限流，旧限流配置不再使用。服务的目录、监听地址和端口由安装时传入的 CLI 覆盖；服务账户不会自动继承当前交互用户的环境变量。不要把密码放进 appsettings、服务命令行、包清单或日志。

本版没有公网反向代理安装脚本。需要公网时由部署者配置 HTTPS，同源转发网页和 `/api/v1/*`，保持请求大小上限与 Cookie 安全设置，不要跳过证书校验；不能把局域网验收当成公网部署完成。

## 备份与恢复

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File 'C:\Program Files\ManagerCore\scripts\Backup.ps1' -Destination 'D:\ManagerCoreBackups\2026-10-12-before-upgrade'
```

目标必须是新目录且位于程序和数据目录之外。脚本按原服务运行状态停服务，复制完整程序和数据，逐项比较原文件和副本 SHA-256，再记录并复验备份清单；备份成功后恢复原运行状态，并核对 ready。备份失败则保留停止状态以便处理错误。前台独立实例必须预先关闭，服务脚本不会终止不属于此 Windows 服务的进程。备份包含身份密钥，脚本限制其目录权限；复制到外部介质时仍需保护访问。

本版没有自动恢复脚本。恢复时在管理员环境进行以下步骤：

1. 停止服务和使用相同资料的前台实例，保存当前程序和完整资料为新的独立备份。
2. 加载 `Deployment.Common.ps1` 后调用 `Test-ManagerCoreBackup '备份目录'`，核对所有文件大小和 SHA-256；缺文件、越界路径、未列出的文件或摘要不同立即停止恢复。该检查是只读的，不会替换资料。
3. 将当前程序和数据目录分别改名保存，再将备份的 `program` 和 `data` 整体复制回清单记录的原路径，恢复匹配版本和权限。
4. 通过备份程序包中的 `Install-Service.ps1` 重新应用服务、LocalService ACL和防火墙；`PackagePath` 必须是仅含包清单列出文件的解压发行包，不能直接指向含 `ManagerCore.install.json` 的程序备份。核对版本/ready，再测试账号、软件、条目和附件。

恢复属于明确的数据替换操作，执行前确认恢复目标和备份版本；不要把备份清单或文档中的示例路径当作无需核对的实际路径。

## 密码重置和卸载

服务停止后使用 CLI 重置指定发布者密码。交互输入不回显，命令行不接收密码：

```powershell
Stop-Service ManagerCore
& 'C:\Program Files\ManagerCore\ManagerCore.Server.exe' reset-password --username publisher --data-dir 'C:\ProgramData\ManagerCore'
Start-Service ManagerCore
```

重置命令提示输入新密码并确认；自动化允许 stdin 重定向输入两行密码和确认，秘密不得保存在普通脚本、命令历史或 Git 中。重置前停止所有使用同一资料的实例，重置后重新登录。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File 'C:\Program Files\ManagerCore\scripts\Uninstall-Service.ps1'
```

卸载仅停止/注销 `ManagerCore` 服务并删除属于此程序的防火墙规则，保留程序目录、数据和备份，输出 `SERVICE_REMOVED_DATA_PRESERVED`。服务仍处于待删除状态时报告失败，需关闭服务管理器等占用句柄后重新核对；不会递归删除用户资料。

发布时检测原输出目录中的运行进程；运行中会在删除文件之前退出。可加 `-SideBySide` 在 `dist/ManagerCore-0.4.0-win-x64` 生成独立候选包。升级时自动应用缺失迁移（0.2.0 增加 Releases 表），原软件、账号及反馈保留；安装包在数据目录 packages 下，随整个数据目录一起备份。

0.3.0 会自动迁移 Software 的稳定标识、接入模式和市场可见标记，以及 Feedback 的来源。保留历史软件市场可见、旧客户端接入和反馈回执。升级前备份整个数据目录；本次迁移不能通过只回退 EXE 来撤销。

0.4.0 服务安装默认同时开放5088和80（均仅Private/LocalSubnet），安装脚本支持 `-HttpPort 0` 禁用80；对应启动参数 `--http-port 0`。默认主机名 root.internal 由独立的 Configure-LocalAccess.ps1 配置，详见 local-access.md。hosts/DNS 修改、服务注册及防火墙仍需管理员权限。
