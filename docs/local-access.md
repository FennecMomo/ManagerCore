# 使用 root.internal 访问 ManagerCore

目标地址为 `http://root.internal`，无需购买域名。它由本机 hosts 或局域网 DNS解析到服务机地址，再连接 HTTP 默认端口 80。域名解析不能指定端口：只修改 hosts、而服务仍仅监听 5088，不能实现无端口访问。

ManagerCore 的目录首页可以匿名访问；只有点击右上角“发布应用”等需要发布者身份的操作时才登录。使用域名不改变软件和反馈的账号归属规则。

## 服务监听

应用配置键为 `ManagerCore:HttpPort`，环境变量为 `ManagerCore__HttpPort`。发行配置 `appsettings.json` 默认设置 `HttpPort=80`，服务同时保留原 5088 端口；不提供该配置时后端选项默认为空。CLI可显式指定端口，或用 `0` 禁用额外 HTTP监听：

```powershell
# 同时监听原有5088和HTTP 80；资料目录按实际安装情况填写。
.\ManagerCore.Server.exe --data-dir 'C:\ProgramData\ManagerCore' --listen-address 0.0.0.0 --port 5088 --http-port 80
# 80被占用、只运行隔离测试或暂时保留原访问方式时禁用额外监听。
.\ManagerCore.Server.exe --data-dir 'C:\ProgramData\ManagerCore' --listen-address 127.0.0.1 --port 5088 --http-port 0
```

同一资料不能同时启动两个服务实例，变更监听前先正常停止原实例。80已被其他程序占用时，应选择禁用额外监听并保留 `:5088`，或者由部署者配置现有反向代理。不能把冲突当成启动成功；本脚本不会停止占用端口的其他程序，也不安装反向代理或配置 HTTP重定向。

## 只在这台电脑使用

先预览将要执行的操作；`-WhatIf` 不备份或写入 hosts，也不创建防火墙规则，可以在普通 PowerShell中运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Configure-LocalAccess.ps1 -WhatIf
```

确认服务已监听 80后，在**管理员 PowerShell**中执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Configure-LocalAccess.ps1
```

默认 `-Address 127.0.0.1` 只维护当前电脑 hosts中的精确 `root.internal` 映射。执行实际修改前会将原 hosts完整备份到同目录的 `hosts.managercore-时间-唯一编号.bak`，保留其他主机映射、别名和注释；已有同名映射会更新，其他别名继续使用原 IP。脚本报告备份路径，不改变路由器、DNS服务器或应用配置。没有管理员权限会明确失败，不会把预览或拒绝访问显示成配置成功。

服务监听正常且名称解析生效后，打开 [root.internal](http://root.internal)。浏览器可能保留名称缓存，必要时关闭对应页面后重新访问；可用 `Resolve-DnsName root.internal` 和 `Test-NetConnection root.internal -Port 80` 辅助核对，但最终仍需浏览器实际打开目录、登录和发布应用。

## 让局域网其他电脑使用

在服务机上使用真实物理网卡的局域网 IPv4，例如 `192.168.3.20`，不要选择 VPN/TUN虚拟网卡地址（例如 `198.18.0.1`）。脚本不自动选择网卡；需要显式传入地址，避免映射到错误网络。

```powershell
# 管理员PowerShell；只在需要其他LAN电脑连接80端口时加OpenFirewall。
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Configure-LocalAccess.ps1 -Address 192.168.3.20 -OpenFirewall -WhatIf
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Configure-LocalAccess.ps1 -Address 192.168.3.20 -OpenFirewall
```

`-OpenFirewall` 可选，仅在服务机创建名为 `ManagerCore-HTTP80-PrivateSubnet` 的 TCP 80入站规则，限制 Private网络、LocalSubnet来源；不开放 Public网络，不改5088规则。已有同名且设置相同的本脚本规则会复用；同名规则属于其他配置或参数被改变时会保留并报告，供管理员检查。服务还须监听 `0.0.0.0` 或实际网卡地址，电脑的网络类别也须符合 Private规则。

**服务机的 hosts只影响服务机本身，不会让整个局域网自动识别域名。** 其他电脑需要各自添加 `服务机IPv4 root.internal` 的 hosts映射，或者由网络管理员在局域网 DNS中添加 `root.internal` 的 A记录，并确保客户端使用该 DNS。给客户端配置 hosts时可运行同一脚本并传入服务机 IP，但不要添加 `-OpenFirewall`；客户端不需要允许80入站。若在客户端使用默认 `127.0.0.1`，会误指向客户端自己。

服务机 IP会随 DHCP变化时，应在路由器做固定租约或由网络管理员维护稳定的地址与 DNS；本脚本不修改这些设置。请从第二台电脑实际打开 `http://root.internal`，检查匿名目录、登录、发布应用和附件/安装包下载。服务器本机访问成功、监听80或创建防火墙规则均不能代替这项验收。

## 登录与恢复

`root.internal` 和 `localhost` 是不同的网站来源，登录 Cookie不共享；从 `localhost:5088` 切到 `root.internal` 后需要重新登录，账号和服务端资料仍然是同一份。`root.internal:5088` 与无端口的 `root.internal` 使用同一主机Cookie，可以保留登录；页面API仍使用相对路径，避免混用不同来源的请求地址。

脚本输出 `LOCAL_ACCESS_CONFIGURED` 只表示它请求的 hosts/可选防火墙操作已完成，不表示服务80监听、浏览器或第二台设备访问通过。失败输出包含失败阶段、是否已改 hosts和备份路径；若 hosts成功后防火墙失败，应根据报告继续处理防火墙，不能将其误认为 hosts也未变化。

需要撤回时，在管理员权限下从 hosts中移除或修正精确的 `root.internal` 条目，保留其他内容；或者核对期间没有其他 hosts变动后再恢复完整备份。若曾添加防火墙规则，只删除 `ManagerCore-HTTP80-PrivateSubnet` 这一条。应用额外监听可通过 `--http-port 0` 禁用。恢复备份和删规则属于机器配置操作。实际部署结果请查看验收记录，不以脚本存在或预览成功代替系统验证。
