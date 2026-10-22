# 应用市场与软件分发（0.5.0）

默认首页为公开应用目录，展示所有账号市场可见的软件名称、简介、发布者和最新版本。尚无安装包的应用显示“暂无安装包”。软件管理、反馈和版本发布管理通过目录右上角“开发者后台”进入，登录后仍只允许所属发布者操作。

## 发布与下载

1. 在“我的软件”登记软件。
2. 在“开发者后台”选择软件，填写版本号并选择安装包，点击“上传并发布”。上传完成后自动出现在市场。
3. 访客无需登录，在目录点击“下载”。历史版本可由发布者在分发页下载。

每次上传一个安装包，支持 EXE、MSI、MSIX、MSIXBundle、ZIP、7Z，非空且不超过 1 GiB。版本使用三段或四段非负数字，例如 `1.2.0`、`1.2.0.3`，各段最多 9 位；前三段前导零和末尾第四段零会规范化（`01.2.0.0` 等同 `1.2.0`）。同一软件同一版本禁止覆盖，重复返回 409。不同软件允许相同版本。市场采用数字最大的版本，后上传的旧版本不会取代新版本。

## HTTP 接口

目录与已上架安装包下载允许匿名访问；历史列表及发布接口要求登录会话 Cookie。发布接口还需 `X-CSRF-Token`，通过 `GET /api/v1/account/csrf` 获取。

| 接口 | 结果与权限 |
| --- | --- |
| `GET /api/v1/distribution/market` | 所有访客可读，返回 `{items:[{id,name,description,publisher,release}]}`；release 可为 null |
| `GET /api/v1/distribution/software/{softwareId}/releases` | 仅所属发布者，返回按版本递减的 `{items:[release]}`，他人的软件统一 404 |
| `POST /api/v1/distribution/software/{softwareId}/releases` | 仅所属发布者，multipart 第一项 version 文本，第二项 package 文件；成功 201，返回 id/version/size/sha256 |
| `GET /api/v1/distribution/releases/{releaseId}/download` | 所有访客可下载已上架软件的安装包；未上架软件包仅所有者可下载，其他情况404；支持 Range、ETag 和原文件名 |

release 包含 `id,softwareId,version,fileName,size,sha256,publishedUtc,downloadUrl`，时间为 UTC。不存在的安装包返回 404，非法格式或空文件 400，超大请求 413，非 multipart 415。能力接口 `GET /api/v1/capabilities` 的 distribution 为 true。

示例上传结构（浏览器已登录）：

```javascript
const { token } = await (await fetch('/api/v1/account/csrf')).json();
const form = new FormData();
form.append('version', '1.0.0');
form.append('package', fileInput.files[0]);
const response = await fetch(`/api/v1/distribution/software/${softwareId}/releases`, {
  method: 'POST', headers: { 'X-CSRF-Token': token }, body: form
});
// 不手动设置 Content-Type，由浏览器生成 multipart boundary。
if (!response.ok) throw new Error(await response.text());
```

客户端响应超时后先刷新已发布版本列表，按版本、大小和 SHA-256 判断是否已成功；相同版本不会自动覆盖。上传流式写入数据目录 packages，随机存储名，文件完整落盘后才登记数据库。失败清理本次文件；进程意外退出留下的临时文件和无数据库记录的包在下次启动清理。备份须包含整个数据目录，不能仅复制数据库。

## 本机安装与更新状态

普通网页不能任意读取 Windows 已安装程序或注册表。浏览器的 getInstalledRelatedApps 也不是通用桌面软件扫描能力，只支持特定关联应用与平台，不能用于识别任意 EXE/ZIP 软件。本版按钮表示服务端可下载版本，不记录或猜测“已安装”。

后续如开发本机辅助程序，应通过稳定 softwareId 返回本机版本与状态；网页将本机版本和服务端版本按数字比较：不存在则“下载”，较低则“更新”，相同或较高则“已安装”。辅助程序未连接或未能识别时应显示“下载”或“状态未知”，不能把断连当成未安装。便携版需要客户端登记自己的位置和版本，不能单靠 Windows 卸载列表判断。此桥接能力不在 0.2.0 内。

参考：[MDN getInstalledRelatedApps](https://developer.mozilla.org/en-US/docs/Web/API/Navigator/getInstalledRelatedApps)。

0.3.0：反馈自动建档的软件初始 isListed=false，未出现在市场。成功发布安装包时在同一次保存中改为市场可见。原软件的可见性通过迁移保留，反馈接收不依赖 isListed 或安装包。


## Agent 代为发布

开发者后台的“AI 上传 / 复制 Agent 提示词”弹出说明，签发30分钟发布凭据，并复制带有本服务 Skill 下载 API 的完整提示。Agent通过 `/api/v1/browser/skills/managercore-publish/download` 下载 Skill ZIP，先阅读技能与 API，再使用其 Python helper发布。无 Python 第三方依赖；不要求账号密码或浏览器 Cookie。

Agent使用独立 `/api/v1/agent/publish/*` 接口，Bearer凭据只适用于当前账号的软件列表、稳定 key建档、版本历史和发布；权限不延伸到账号设置、反馈管理或其他发布者。未发布的新建档项目不会出现在市场，成功发布后才上架。凭据在每次请求开始验权，修改/重置密码会使其失效。

完整范围、过期处理、超时查询恢复和使用方式见 [Agent 发布说明](agent-publishing.md) 及 [Skill API参考](../skills/managercore-publish/references/api.md)。
