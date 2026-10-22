# 反馈客户端的软件选择

`GET /api/v1/feedback/software` 匿名返回 `{ "items": [...] }`，用于 WorkHelper 等反馈客户端填写服务地址后选择软件。响应禁止缓存。

每项含 `id`、`name`、`description`、`publisher`、`registrationToken`。只列出 `IsListed=true` 且 `AcceptsFeedback=true` 的软件；未公开的软件不参与发现。名称不唯一，客户端必须保存服务地址与稳定 `id`，不能按名称定位工单归属。

需要软件接入凭据的公开软件由接口返回该软件的提交凭据，客户端随 `POST /api/v1/feedback` 通过 `X-Software-Registration` 传入。此凭据仅允许对指定软件提交反馈，不授予账号、发布、工单管理或读取其他反馈的权限。没有接入凭据要求的软件返回 `null`。客户端不应在日志、MCP 查询结果或用户提示中回显凭据。

提交时仍须生成并持久化每条反馈自己的 `submissionId` 与 `X-Feedback-Token`。图片与正文走原有 multipart 接口，进入选定软件的管理工单列表。切换配置只影响新发送记录；已入队的目标软件、原始提交内容与凭据应在重试时保持一致。

此接口不改变 `/api/v1/software` 的登录与归属限制，也不公开未发布项目。旧服务没有该路由时，客户端提示更新服务，不能把管理接口错误当成空列表。无需数据库迁移。
