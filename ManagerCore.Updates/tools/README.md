# 内嵌 xdelta3

`xdelta3.exe` 从本机 `E:/etc/ResourceManager/tools/delta/xdelta3.exe` 只读复制，源项目记录其上游为 [jmacd/xdelta v3.2.1 的 Windows x86_64 正式附件](https://github.com/jmacd/xdelta/releases/tag/v3.2.1)。复制后已核对本文件的 SHA-256：

```text
2081fb24a7b8a89d068b58e7d9353647d5fc1512a68bb6a37f71fc60ca84d943
```

源项目记录的原始 ZIP SHA-256 为 `8754db3a662156d0c13dcef140d94b36b2a5aadd6aa6b4f65bf30ff036724924`。本次没有重新下载上游附件。

版权属于 Joshua MacDonald 等上游作者，Apache 2.0 授权全文保留于 [LICENSE](LICENSE)。C# 包装器改写自 ResourceManager 的 MIT 代码，原版权及许可保留于 [../LICENSE.ResourceManager.txt](../LICENSE.ResourceManager.txt)。

补丁算法标识为 `xdelta3-3.2.1-lzma`。生成命令为 `-9 -S lzma -e -f -s source target patch`，应用命令为 `-d -f -s source patch target`。版本 3.2.1 的默认整文件校验没有被关闭；不要用不同版本解码器替换内嵌文件。工具会先解压到一次性临时目录，校验上述 SHA-256，再启动隐藏进程；调用结束会清理工具和失败输出。

该原生工具需要 Windows。共享客户端在其他 .NET 10 平台仍可检查并下载完整包；差分不可用时会说明原因并回退完整包。
