# ManagerCore Agent 发布 API

## 会话与调用

网页复制提示给 Agent 提供 `{server,token,expiresUtc}` JSON。token 有效 30 分钟，只允许代表当前发布者列出/建档软件和发布版本，不能替代网页 Cookie、密码或反馈凭证。使用 `Authorization: Bearer token` 调用 `/api/v1/agent/publish/*`，不需要 CSRF。过期或无效返回 401，停止写请求，向用户取得新会话。

服务端在每个请求开始时检查权限和有效期；请求开始时有效的上传，不会因为流式传输中途越过 expiresUtc而自动撤销。退出浏览器不会撤销已经签发的 token，修改密码或管理员重置密码会使其失效。Agent所在环境必须能访问提示中的局域网站点；云端环境不能访问本机 hosts或内网地址时，应改由能访问该站点的本机 Agent执行，不能随意换 server或把 token送到另一台服务。

会话保存到仓库外、当前用户可读的临时私有目录。Unix 文件权限须为 600；Windows 应使用用户私有目录及 ACL。不要把 token 放进命令行参数、环境说明、日志、安装包或最终回复。helper 只接受 `--session`，没有更换 server 或传入 token 的命令行选项；固定会话 origin，不跟随重定向，不跳过 HTTPS证书校验。

```text
python scripts/publish.py --session /private/temp/session.json list
python scripts/publish.py --session /private/temp/session.json create --software-key com.example.myapp --name "My App" --description "软件简介"
python scripts/publish.py --session /private/temp/session.json list --software-id SOFTWARE_UUID
python scripts/publish.py --session /private/temp/session.json publish --software-id SOFTWARE_UUID --version 1.2.0 --package /absolute/path/MyApp.zip --verify-download
```

Windows 可使用同样的参数和带引号的绝对路径。helper 仅依赖 Python 3.10+ 标准库，不自动构建、不自动打包、不修改项目版本或发布者账号资料。

## 软件与版本

| 方法/路径 | 输入与结果 |
| --- | --- |
| `GET /api/v1/agent/publish/software` | 返回 `{items:[{id,name,description,softwareKey,...}]}`，仅当前发布者 |
| `POST /api/v1/agent/publish/software` | JSON `{softwareKey,name,description?}`；201新建，200复用同一 owner/key，不覆盖已有资料 |
| `GET /api/v1/agent/publish/software/{id}/releases` | 返回 `{items:[{id,version,fileName,size,sha256,publishedUtc,downloadUrl}]}`，仅所属发布者；不可访问的软件返回404 |
| `POST /api/v1/agent/publish/software/{id}/releases` | multipart，第一项 `version` 普通文本，第二项 `package` 文件；成功201返回 `{id,version,size,sha256}` |
| `GET /api/v1/distribution/releases/{id}/download` | 已上架软件的包可匿名下载；支持 Range，不需要 Bearer token |

`softwareKey` 是项目持续复用的稳定标识，3–100 位小写字母、数字、点、下划线或连字符，第一位须为字母或数字；输入 trim 后转小写。不要从显示名称猜测其他软件的归属。名称 1–100 字，描述最多2000字。helper 的 `create` 先查同 key，已有软件直接复用；新建响应不确定时只查询该稳定 key，不重复 POST。

版本为三段或四段数字，每段最多9位。前导零去除，第四段为0时去除第四段：`01.2.0.0` 规范化为 `1.2.0`。同一软件同一规范化版本只能发布一次，禁止覆盖；不能自行增加版本号绕过冲突。

安装包必须为已有的非空发行产物，最多1 GiB，扩展名为 `.exe .msi .msix .msixbundle .zip .7z`。文件名最多180字，不包含路径、控制字符或 Windows非法文件名字符。不要将整个源码目录、开发配置、密钥、数据库、反馈附件或用户资料打包上传。

## 完整性与恢复

helper 上传前读取本地文件计算大小和 SHA-256，并查询版本历史。同版本大小/哈希相同返回 `already_published`，无需重新上传；不同则报冲突。上传使用 `http.client` 流式发送，明确 Content-Length和随机 multipart boundary，version先于package；发送时再次计算哈希，内容变化时在关闭 boundary前中断，避免将变化内容登记为完整版本。

正常上传后也查询历史，核对回执 ID、规范化版本、大小、SHA-256和下载地址。下载地址必须与会话 origin相同且对应该 release ID。`--verify-download` 再匿名流式 GET下载并复核大小/哈希，不把完整安装包保存在内存，也不携带发布 token。

POST连接中断、超时、409或5xx可能发生在发布已成功之后；helper最多查询历史3次恢复确认，绝不自动重发 POST。查到同内容视为恢复成功，查到不同内容报冲突，仍查不到则以未确认结束。保留原版本与原产物，取得有效会话后先查询历史，再决定是否重试原发布命令；不要猜测成功、覆盖或自动发新版本。正常输出包含 `outcome,softwareId,release,downloadVerified`，不含token。

常见错误：400请求无效、401会话过期/无效、403无权限、404不存在/不可访问、409冲突、413过大、415类型不支持、429限流、507服务端存储不可用。helper不回显任意错误响应正文，避免把凭证带入日志。`downloadVerified=false` 表示历史元数据已核验，但未做完整下载字节验证。
