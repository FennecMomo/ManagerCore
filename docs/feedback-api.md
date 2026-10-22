# ManagerCore API v1

所有接口与网页同源。发布者使用 ASP.NET Identity 会话 Cookie；匿名反馈客户端使用每条反馈独立的 `X-Feedback-Token`；自动建档接入还携带仅限单软件的 `X-Software-Registration`。不要将发布者密码、会话 Cookie 或统一后台 API 密钥放进发行的软件。HTTP 适用于受控局域网；公网部署必须通过 HTTPS，浏览器和客户端均不得跳过证书验证。

## 发布者账号与软件

管理写请求（包括注册、登录）先调用 `GET /api/v1/account/csrf`，保存响应 Cookie，读取 `{ "token": "..." }`，再使用 `X-CSRF-Token` 请求头。注册/登录更换身份后重新读取 CSRF token；后续请求继续携带同一 Cookie 容器。

| 方法与路径 | 请求/行为 |
| --- | --- |
| `POST /api/v1/account/register` | `{username,password}`；成功自动登录 |
| `POST /api/v1/account/login` | `{username,password}`；建立 30 天持久会话 |
| `GET /api/v1/account/me` | 当前账号 `{id,username}`，未登录 401 |
| `POST /api/v1/account/logout` | 注销，须登录与 CSRF |
| `POST /api/v1/account/change-password` | `{currentPassword,newPassword}`，须登录与 CSRF |
| `GET /api/v1/software` | 返回当前账号的软件 `{items:[...]}` |
| `GET /api/v1/software/{id}` | 查看自己的软件；其他账号或不存在返回 404 |
| `POST /api/v1/software` | `{name,description,acceptsFeedback}`；创建后返回包含 `id` 的软件 |
| `PATCH /api/v1/software/{id}` | 同上三个字段，提交完整资料；改变名称不会改变稳定 ID |

用户名为 3–32 位 ASCII 字母、数字或下划线。密码只需非空，最多 128 字符，允许短密码、纯数字，不要求字符组合；登录输错密码不会锁定账号。软件名称 1–100 字、描述最多 2000 字。关闭 `acceptsFeedback` 后拒绝新的反馈，已有反馈仍可查询、处理和按原凭证重试。

## 0.3.0 首条反馈自动建档（无需发布或上架）

发布者登录后在“用户反馈 → 快速接入 API”填写稳定软件标识和名称，生成并保存 registration.json。此时不会创建软件记录。客户端首次有效提交通过正文、附件和凭据检查后，软件记录与反馈在同一次数据库提交中建立。默认 `isListed=false`，只有所属账号能在“我的软件”和反馈页看到；后续成功上传安装包才进入市场。已登记软件从来不需要先有安装包才能反馈。

也可在发布者会话中调用：

```http
POST /api/v1/software/feedback-registration
X-CSRF-Token: <登录后重新获取的页面 token>
Content-Type: application/json

{"softwareKey":"com.company.myapp","name":"我的软件"}
```

返回 `{softwareId,softwareKey,registrationToken,registered}`。客户端配置另加服务地址 `server`（如 `http://192.168.1.10:5088`）。接口只签发接入资料，不新建项目。后续提交沿用下面的原 JSON/multipart 格式，仍必填 softwareId，再添加请求头：

```http
X-Software-Registration: <registrationToken>
X-Feedback-Token: <本条反馈独立随机凭证>
```

- softwareKey 规范化为小写，3–100 位 ASCII 字母、数字、点、下划线或连字符，首位须字母或数字。它是发布者命名空间内的稳定标识，不应随版本或显示名称改变。不同账号可用同一 key，得到不同 softwareId；同账号同 key 始终复用一个项目。
- 若已有软件，签发请求加 `softwareId` 关联原项目（网页也可选择）。首条成功反馈绑定 key，不按名称合并；名称相同不代表同一软件。其他账号的 ID 返回 404，冲突绑定返回 409。
- registrationToken 是服务端签发的单软件提交凭据，绑定账号、软件 ID、key 与初始名称。允许随对应客户端分发，不是账号密码或后台管理密钥，不能为其他软件建档、改归属、读反馈管理数据或发布安装包。公开软件 ID 本身不是授权凭证；自动建档项目后续提交仍必须带该凭据。
- 凭据不设定期过期，不要求终端用户登录。资料被修改或用于另一个软件返回 404。可在“我的软件”关闭接收新反馈；已有回执仍可查询/关闭/原样重试。任何获得此单软件凭据的人可以向该软件提交反馈，这是匿名反馈的预期权限，仍受限流和内容限制。
- 服务器 Data Protection keys 必须随数据备份。重新签发的凭据可以重试原反馈，不会改变内容指纹。软件重命名不影响已签发凭据，且不会由旧凭据覆盖已有软件资料。
- 首次请求失败、附件非法、取消或数据库保存失败不留下空软件；并发首条请求通过进程写锁、稳定 ID 和数据库唯一约束避免重复软件与反馈。原 `(softwareId,submissionId)` 幂等规则不变。

**兼容性：** 0.2.0 及之前的软件、反馈、附件、回执 token 和内容指纹保持兼容。原软件 ID 接入不强制新增头，即使之后关联了 key，原客户端也能继续提交；新自动建档项目则必须带单软件凭据。迁移为历史反馈补 `source=api`，保留既有市场可见状态。无需修改 ResourceManager 客户端或迁移它的数据。

## 匿名提交、查询与关闭

`POST /api/v1/feedback` 必须携带 `X-Feedback-Token`。token 是密码学随机生成的 32 字节，经不带填充的 Base64URL 编码后得到 43 个字符。**首次请求前先持久化 submissionId 和 token，重试不能重新生成。** 服务端仅存 token 哈希，不返回 token。

无附件可直接提交 `application/json`：

```json
{
  "softwareId": "快速接入或已有软件详情中获取的 UUID",
  "submissionId": "每条反馈生成并先持久化的 UUID",
  "category": "Problem",
  "title": "无法打开文件",
  "body": "具体操作步骤、预期和实际结果",
  "reporterName": "可选显示名",
  "appVersion": "1.2.3",
  "osDescription": "Windows",
  "osArchitecture": "X64",
  "processArchitecture": "X64"
}
```

必填为 `softwareId`、`submissionId`、`category`、`title`、`body`；其他字段可省略。分类固定为 `Problem`（问题）、`Suggestion`（建议）、`Experience`（体验）、`Other`（其他），使用名称字符串。标题 1–120 字、正文 1–10000 字；可选显示名最多 80 字、版本最多 40 字、系统描述最多 200 字、两项架构各最多 30 字。JSON metadata 最多 64 KiB。

有附件使用 `multipart/form-data`：第一项必须是名为 `metadata` 的上述 JSON 普通表单字段，其后只允许文件项，推荐文件字段名 `files`。不要手动设置缺少 boundary 的 Content-Type。最多 10 个非空附件；图片单个最多 10 MiB，其他附件单个最多 25 MiB，总附件最多 50 MiB，完整请求最多 55 MiB。文件名最多 180 字，不允许路径、控制字符或 Windows 非法文件名字符。

| 附件种类 | 允许扩展名 |
| --- | --- |
| 图片 | `.png .jpg .jpeg .gif .webp .bmp` |
| 其他 | `.txt .md .log .json .jsonc .csv .tsv .pdf .docx .xlsx .pptx .zip .gz .tgz` |

第一次提交成功为 201；同一 `softwareId + submissionId`、同 token 和相同规范化 metadata/附件内容重试为 200，返回同一条反馈的当前回执，不创建副本。相同 ID/token 但内容改变返回 409；另一 token 使用同一提交 ID返回 404。附件重试必须保持原始文件名和内容，不能在重试时改用新日志。首次请求成功但客户端未收到回执时，使用原请求重试即可恢复回执。

回执格式如下，时间为 UTC：

```json
{
  "id": "反馈 UUID",
  "softwareId": "软件 UUID",
  "submissionId": "客户端提交 UUID",
  "status": "PendingReview",
  "rejectionReason": null,
  "createdUtc": "2026-10-12T00:00:00Z",
  "updatedUtc": "2026-10-12T00:00:00Z"
}
```

`GET /api/v1/feedback/{id}` 查询回执，`POST /api/v1/feedback/{id}/close` 由提交者关闭，两者均携带原 `X-Feedback-Token`，不需要账号或 CSRF。格式有效但 token 不匹配时与不存在一样返回 404；缺失或错误格式的 token 返回 400。已完成或已由用户关闭的反馈重复关闭返回当前回执。

状态为 `PendingReview`、`Accepted`、`Rejected`、`Completed`、`UserClosed`。默认每来源 IP 每分钟 60 次反馈接口请求、每软件和来源 IP 每分钟 12 次提交，可通过配置调整；触发限制返回 429，客户端按 `Retry-After` 重试。网络超时不能当作服务端未收到，必须保留提交 ID和 token。

## 发布者管理反馈

全部须登录，服务端按软件归属检查，其他账号无法读取条目或附件。写状态还须 `X-CSRF-Token`。

| 方法与路径 | 参数/行为 |
| --- | --- |
| `GET /api/v1/manage/feedback` | `softwareId`、`status`、`category`、`query`、`page`、`pageSize`；返回 `{items,total,page,pageSize}` |
| `GET /api/v1/manage/feedback/stats` | 当前账号所有软件的总数与各状态数量 |
| `GET /api/v1/manage/feedback/{id}` | 正文、环境、状态和附件资料 |
| `PATCH /api/v1/manage/feedback/{id}/status` | `{status,rejectionReason}`；发布者可设置 Accepted、Rejected、Completed |
| `GET /api/v1/manage/feedback/{id}/attachments/{attachmentId}` | 归属检查后下载/显示，支持 HTTP Range |

默认 `status=processing` 只含待审核与已接受，`status=all` 查看全部，其余使用单个状态名称。默认第 1 页，每页 20 条，可设 1–100。搜索最多 200 字。拒绝须给出 1–1000 字原因；已完成或用户关闭的条目不能重新更改状态。发布者接受/完成不会代理匿名用户的关闭凭证。

错误通常使用 Problem Details JSON，客户端根据 HTTP 状态判断：400 请求无效，401 未登录，403 软件停止收集或管理权限不足，404 不存在/不可访问，409 内容冲突或状态已结束，413 请求过大，415 媒体类型不支持，429 限流，507 存储不可用。不要将暂时的网络或存储失败显示成反馈已被拒绝。

## 主框架模块边界

账号和软件归属属于主框架，反馈使用稳定 softwareId。0.2.0 已提供独立的软件分发模块、安装包上传和市场下载，参见 [分发 API](distribution-api.md)。分发使用主框架的软件归属，拥有独立路由和数据模型。

## 反馈展示与来源筛选

网页默认显示当前发布者全部软件、全部状态，提供项目、分类、状态、接入来源、标题/正文搜索和每页 20/50/100 条；“清除筛选”恢复全部状态。已完成、已拒绝和用户关闭条目可以直接查到。列表返回 `bodyPreview`（最多 240 字）、版本、提交者及附件数量，详情保留完整正文、环境和附件。

`GET /api/v1/manage/feedback` 新增 `source=api|auto|all`（省略也是全部来源）。api 表示原软件 ID 接入，auto 表示携带单软件凭据接入；来源由服务器记录，客户端不可伪造 metadata 来源。此平台尚未接入 GitHub Issue，不显示不存在的 GitHub 来源。为保持 HTTP 兼容，列表 API 省略 status 时仍是 processing；网页显式请求 status=all。详情及列表的 source 为新增响应字段，旧客户端可忽略。

0.4.0 默认入口改为匿名应用目录；点击“发布应用”才进入登录检查，有效会话 Cookie 自动跳过登录页。账号 Cookie 为 30 天持久 Cookie，退出清除，修改密码/本机重置按现有 Identity 安全戳更新规则处理。Cookie 按主机保存，localhost、IP 和 root.internal 不共用登录状态，同一主机的80与5088端口可共用。管理和反馈权限边界不变。
