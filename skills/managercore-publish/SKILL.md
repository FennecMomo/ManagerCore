---
name: managercore-publish
description: 将用户已授权的本地软件构建产物发布到 ManagerCore，使用网页提供的短期发布会话，按稳定软件标识复用软件并校验版本、大小和 SHA-256。适用于发布安装包或发行压缩包，不用于上传源码或接入反馈。
---

# 发布到 ManagerCore

使用下载包内的 [API 说明](references/api.md) 和 [Python helper](scripts/publish.py)。先读取这两个文件，再执行 helper；无需全局安装 Skill，也不需要发布者 Cookie、账号密码或第三方 Python 库。

1. 将网页提示中的 `{server, token, expiresUtc}` JSON 保存到仓库之外的临时私有目录，使用 `--session` 指向该文件。token 仅有效 30 分钟，不打印、不写入源码、构建产物、普通日志或最终回复；过期后向用户取得新的网页授权。
2. 从项目的发行配置、构建说明和既有产物确认稳定 `softwareKey`、软件、版本和真实安装包路径。用户已授权的发布无需重复确认；若产物或构建方式缺少上下文，先解决这些具体信息。不要自动上传源码目录、秘密配置、数据库或用户资料。
3. `list` 查看当前发布者的软件。按稳定 `softwareKey` 或用户指定的 softwareId 选软件，不能按相同显示名称推断归属。需要建档时执行 `create`，相同 owner/key 复用已有记录且不覆盖资料。
4. 执行 `publish --software-id ... --version ... --package ...`。保持用户指定的版本，不自动加版本号或覆盖已有版本。同版本、大小和 SHA-256 相同即成功复用；内容不同则停止并说明冲突。
5. 以 helper 核验后的软件 ID、版本、包大小、SHA-256 和下载地址报告结果。需要字节级下载验收时加 `--verify-download`。超时或冲突后只通过查询恢复确认，未确认不能称为发布成功或盲目重复 POST。完成后清理临时会话文件。

命令示例、凭证范围、上传协议和失败恢复详见 [references/api.md](references/api.md)。
