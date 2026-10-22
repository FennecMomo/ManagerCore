# ManagerCore 客户端更新示例

此示例使用相邻的 `ManagerCore.Updates` .NET 10 类库，检查服务端最新版本并将已校验的新包准备到缓存。Windows x64 可优先使用增量；其他平台可以下载完整包。

在仓库或 SDK ZIP 的解压根目录运行：

```powershell
dotnet run --project examples/UpdateClient -- --server http://root.internal --software-id 软件GUID --current-version 1.0.0 --base-file C:\App\original-1.0.0.zip --cache-dir C:\App\update-cache
```

`--base-file` 指向实际旧发行文件；该路径不存在时会检查并下载完整包。EXE 可用原始 EXE，ZIP/MSI 等必须使用原旧安装包，不能使用解压目录。版本由宿主提供，不从文件名猜测。相同或更高版本不降级；最新为访问地址时打印地址并退出码 2，不当作文件安装。

成功时打印 `Method: delta/full/cache`、完整包回退原因（如有）和已校验目标路径。原基包不被覆盖，宿主应在适当时机退出、备份、安装或解压替换、重启，并保留用户数据。下载成功不表示已经安装。

Ctrl+C 取消会结束当前操作，退出码 130；其他错误退出码 1。准备完成或没有较新版本时退出码 0。实际应用可直接引用库并使用 `CheckAsync`、`DownloadPreferredAsync`，参见 [类库说明](../../ManagerCore.Updates/README.md)。

SDK 可从当前 ManagerCore 站点匿名获取：`GET /api/v1/browser/sdks/managercore-updates/download`。在仓库环境完整协议见 [更新 API](../../docs/update-api.md)；SDK ZIP 自带类库说明、固定 xdelta3 工具、来源和许可证。
