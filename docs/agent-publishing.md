# 让 Agent 发布本地软件产物

发布者在网页“开发者后台”点击“AI 上传 / 复制 Agent 提示词”。提示包含服务地址、30分钟有效的发布 token和过期时间；将提示交给正在处理本地项目的 Agent即可在这次授权范围内发布，不需要交出账号密码或浏览器 Cookie。

Agent从提示指定的同一服务下载 `GET /api/v1/browser/skills/managercore-publish/download`，解压到临时目录，先读取包内 `managercore-publish/SKILL.md`，再读取其引用的 API说明和 Python helper。也可直接查看 `GET /api/v1/browser/skills/managercore-publish/SKILL.md`。这是一份项目提供的可下载 Skill，不安装到全局 Skill目录。

会话 JSON须保存在仓库之外的临时私有目录；不要把复制提示、token或session.json提交到 Git、写入发行包或放到普通日志。helper使用 `python scripts/publish.py --session 私有会话文件 list/create/publish`，只依赖 Python3.10+ 标准库，不接受其他 server覆盖、不跟随重定向、不打印 token。授权过期后需重新在网页生成提示。

token在每个请求开始时验权；开始时有效的上传可继续完成，过期后不能再启动新的查询或上传。退出浏览器不会撤销已签发 token，改密或管理员重置密码会使其失效。Agent必须能访问提示中的服务地址；`root.internal` 的本机 hosts和 LAN网络不会自动提供给云端 Agent，无法访问时应使用同一局域网内可访问服务的本机 Agent，不要换成其他 origin或转发凭证。

Agent应从现有构建和发行说明确认稳定软件标识、版本号与实际产物，不能直接压缩源码、私有配置或用户资料。已有明确发布授权不需要再重复确认；若项目没有明确的构建方式、产物或稳定标识，应先补齐这些信息。软件按 owner/softwareKey复用，不能按同名猜测归属，创建操作不会覆盖已有软件名称或简介。

发布前会计算安装包大小和 SHA-256并查询历史；相同版本同内容直接复用，不同内容停止。上传成功仍会读取历史核验 ID、版本、大小、哈希和下载地址，可选匿名完整下载再核对哈希。上传超时或冲突后仅查询恢复，不盲目重发、不覆盖、不自动增加版本号。确认成功后 Agent应报告软件、版本、大小、SHA-256和可用下载地址，并删除临时会话文件。

接口与命令完整说明位于可下载 Skill的 `references/api.md`；源文件位于仓库 [managercore-publish](../skills/managercore-publish/SKILL.md)。普通网页上传仍使用原有会话与 CSRF；Agent短期发布权限只用于本次用户授权的发行操作。
