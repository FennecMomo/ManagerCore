# ManagerCore 更新 SDK

独立 .NET 10 类库，无 NuGet 依赖。将 `ManagerCore.Updates` 目录保留原结构并添加项目引用即可使用；内嵌的 xdelta3、Apache 许可和 ResourceManager MIT 归属说明应随源码分发保留。SDK 的公开下载由 ManagerCore 提供，不需要 Agent 发布凭证。

```csharp
using ManagerCore.Updates;

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
var client = new UpdateClient(http);
var plan = await client.CheckAsync(
    new Uri("http://server:5097/"),
    Guid.Parse("软件的稳定 GUID"),
    "1.0.0",
    @"C:\App\current-package.zip",
    cancellationToken);

if (plan.UpdateAvailable && plan.Latest?.Kind == "package")
{
    PreparedUpdate prepared = await client.DownloadPreferredAsync(
        plan, @"C:\App\current-package.zip", @"C:\App\update-cache", cancellationToken);
    Console.WriteLine(prepared.Path);
    Console.WriteLine(prepared.Method); // delta / full / cache
    Console.WriteLine(prepared.FallbackReason);
}
```

可运行示例为 `examples/UpdateClient`。在 SDK 解压根目录执行：

```powershell
dotnet run --project examples/UpdateClient -- --server http://server:5097 --software-id 软件GUID --current-version 1.0.0 --base-file C:\App\current-package.zip --cache-dir C:\App\update-cache
```

`server` 是服务根 URL；当前 ManagerCore 按站点根路径部署，例如 `http://root.internal/` 或 `http://server:5097/`。`CheckAsync` 将本地基包的实际 SHA-256 作为 `baseSha256` 查询参数；找不到基包时省略该参数，允许下载完整包。基包必须是原发布包的完整字节，例如原 ZIP、安装包或单文件 EXE；已经解压的目录、被修改的运行文件或仅版本号相同的包不能作为匹配基包。调用方提供的当前版本接受三段或四段数字，SDK 不从任意文件中猜测版本。

检查接口是 `GET /api/v1/distribution/software/{id}/updates?currentVersion=...&baseSha256=...`，返回 schema 1 的 `UpdateCheckResponse`。`Latest` 总是最新发布，可能为访问地址；只有存在较新文件发布时 `FullPackage` 才存在，`Delta` 只在服务端准备好且基包匹配时存在。相同版本或更高的当前版本不下载、不降级；访问地址发布的 `Kind` 为 `link`，调用文件下载会抛出 `NotSupportedException`，宿主可显示其 `Url`。`CheckAsync` 返回的 `ServerBase` 仅供本地解析相对下载 URL，不参与 JSON 协议；手动构造或反序列化计划时要补上它。

准备文件时会再次计算基包 SHA-256，并核对补丁的来源版本、目标版本、软件和发布 ID、算法、大小及 SHA-256。补丁必须小于完整目标包大小的 60%。重建文件写入独立缓存临时文件，目标大小及 SHA-256 与完整包一致后才成为准备完成的包。差分不适用、下载失败、校验失败、无法运行 xdelta3 或重建失败时，客户端尝试下载完整包，`FallbackReason` 保留原因。完整包也必须通过大小及 SHA-256 校验；完整包失败直接抛出异常，宿主可以展示错误并稍后重试。调用方取消不会触发完整包回退。

SDK 支持 HTTP Range 续传：意外退出留下的 `.download` 文件会在下次请求续传；若服务端返回完整 HTTP 200 则从头覆盖临时下载。所有完成的下载重新校验 SHA-256，错误范围、超长、截断、哈希错误及已处理取消会清除该次临时文件。成功准备的包可按内容校验后复用。缓存清理周期由宿主管理，请不要把原基包放在 SDK 的生成缓存文件路径上。

SDK 仅准备发布包，不安装、不退出宿主、不覆盖当前基包。宿主负责在适当时机停止应用、备份、按包格式安装或替换、重启和失败恢复。ZIP、MSI 等包不能直接当作运行 EXE 覆盖。示例只打印待安装路径，不执行替换。

`BinaryDelta.CreateAsync(source, target, patch, token)` 和 `ApplyAsync(source, patch, target, token)` 供后端或宿主独立使用。输出与输入必须不同；失败保留已有输出，取消结束子进程并清理临时工具及未完成输出。服务端生成补丁后仍应执行一次应用和目标哈希校验，并在达到 60% 阈值时只提供完整包。
