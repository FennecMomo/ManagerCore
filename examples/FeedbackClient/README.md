# 通用反馈 C# 示例

独立 .NET 10 控制台，无第三方依赖，不包含发布者账号、密码或共享 API 密钥。可使用已有软件 ID，或在“用户反馈 → 快速接入 API”保存 registration.json 后直接提交，首条成功反馈自动建档，无需预先登记或发布。

```powershell
dotnet run --project .\examples\FeedbackClient -- submit --server http://127.0.0.1:5088 --software SOFTWARE_GUID --category Problem --title "示例问题" --body "这里是复现步骤" --state "$env:LOCALAPPDATA\ManagerCoreFeedbackSample\issue-1.json"
```

附带文件时追加一个或多个 `--file "C:\absolute\error.log"`。没有附件发送 JSON；有附件发送 metadata 在第一项的 multipart。可选 `--reporter` 和 `--app-version`。示例自动采集系统和进程架构。

```powershell
# 连接中断、超时或第一次成功回执丢失时，重发原始请求。
dotnet run --project .\examples\FeedbackClient -- send --state "$env:LOCALAPPDATA\ManagerCoreFeedbackSample\issue-1.json"
# 查看处理状态或由提交者关闭。
dotnet run --project .\examples\FeedbackClient -- query --state "$env:LOCALAPPDATA\ManagerCoreFeedbackSample\issue-1.json"
dotnet run --project .\examples\FeedbackClient -- close --state "$env:LOCALAPPDATA\ManagerCoreFeedbackSample\issue-1.json"
```

第一次网络请求之前，示例生成 UUID submissionId 和 32 字节随机 token，并先将原始 metadata、附件路径/大小/哈希和 token 原子保存到状态文件。重试复用这些值，重新核对附件内容；成功后持久化回执 ID。网络中断、429 和服务端 5xx 最多自动尝试 3 次，其余错误直接报告。查回执或关闭前若未保存回执 ID，可先 `send` 恢复原回执。

状态文件内的 token 是这条反馈的私有凭证，持有者可以查询或关闭该反馈。请存入当前用户私有目录，正式客户端应使用受限目录或系统安全存储；不要分享、提交 Git、打印到普通日志或将它当作全软件通用密钥。丢失 token 后不能凭软件 ID 或 submissionId 找回匿名反馈。新反馈必须使用新的状态文件，不能编辑旧状态文件后冒充重试。

示例由服务器执行格式和附件限制，具体边界见 [反馈 API](../../docs/feedback-api.md)。实际产品应在上传前显示这些限制、征求用户是否携带诊断附件，并明确失败后的继续重试入口。

自动建档方式：

```powershell
dotnet run --project .\examples\FeedbackClient -- submit --registration-file "C:\path\registration.json" --title "示例问题" --body "复现步骤" --state "$env:LOCALAPPDATA\ManagerCoreFeedbackSample\auto-1.json" --file "C:\path\error.log"
```

registration.json 包含 `server`、`softwareId`、`registrationToken`，来自网页或发布者签发接口。示例从文件读取配置，并将单软件接入凭据连同首次提交状态保存；后续 send 自动复用，query/close 只使用私有回执 token。`--server` / `--software` 可省略；显式提供时必须与接入资料一致，避免将接入资料误发给别的服务。不要将发布者登录凭证嵌入配置。老版本状态文件仍可使用。
