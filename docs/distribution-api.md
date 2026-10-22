# 应用市场与软件分发（0.8.0）

默认首页为公开应用目录。右上角“开发者后台”进入管理页面，未登录时显示登录，有有效Cookie时直接进入。每个账号管理自己的软件；市场展示所有账号已上架应用。

## 发布与访问

在开发者后台选择软件和发布方式：

- 安装包：填写版本并上传 EXE、MSI、MSIX、MSIXBundle、ZIP或7Z，非空且不超过1 GiB；市场显示“下载”。
- 访问地址：填写版本和完整HTTP/HTTPS地址，可以是局域网服务或网站；市场显示“访问应用”，在新标签页打开。服务端仅登记地址，不抓取远程文件。

版本为三段或四段数字，例如1.2.0、1.2.0.3，各段最多9位；前导零和末尾第四段零会规范化。市场采用数字最大的版本。安装包与访问地址共享同软件的版本序列，同版本不覆盖。发布成功后软件上架。

## HTTP接口

网页管理接口使用登录Cookie，无需CSRF预请求或请求头。未登录返回401，其他账号的软件返回404。目录与已上架内容可匿名访问。

| 接口 | 结果 |
| --- | --- |
| `GET /api/v1/distribution/market` | `{items:[{id,name,description,publisher,publisherId,publisherAvatarUrl,release}]}`，release可为null |
| `GET /api/v1/distribution/software/{id}/releases` | 当前账号软件的版本历史，按版本递减 |
| `POST /api/v1/distribution/software/{id}/releases` | multipart，第一项version文本，第二项package文件；成功201 |
| `POST /api/v1/distribution/software/{id}/links` | JSON `{version,url}`；登记访问地址，成功201 |
| `GET /api/v1/distribution/releases/{id}/download` | 安装包支持Range、ETag和原文件名；访问地址返回302 |

publisher使用发布者昵称，未设置时回退登录用户名；publisherAvatarUrl为空时使用默认字母头像。联系邮箱等个人资料不包含在市场响应中。

release包含 `id,softwareId,version,kind,url,downloadUrl,fileName,size,sha256,publishedUtc`。kind为package或link；package的url/downloadUrl为站内下载路径，link的两者为访问地址，size为0、文件名与sha256为空。时间为UTC。客户端应按kind显示。

```javascript
// 已登录，登记网页应用访问地址。
const response = await fetch(`/api/v1/distribution/software/${softwareId}/links`, {
  method: 'POST', headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ version: '1.0.0', url: 'http://intranet:8080' })
});
if (!response.ok) throw new Error(await response.text());
```

安装包流式保存到数据目录packages，完整落盘后才登记数据库；失败清理本次文件，启动清理孤立包。链接记录不需要本地包文件。备份包含完整数据库、packages、附件和身份密钥。

新版本完整包发布后，后台自动准备有收益的增量包；增量任务、指定版本对补建、客户端检查更新与 SDK 详见 [更新 API](update-api.md)。备份同时包含 `deltas` 目录。普通网页仍显示完整包下载；客户端接入更新协议后才能根据实际本机基包选择增量。

## Agent发布

开发者后台的安装提示词让Agent通过 `/api/v1/browser/skills/managercore-publish/download` 下载Skill，安装到用户级技能目录，保存长期connection.json。后续直接调用Skill发布本地项目产物或访问地址，无需再次复制提示词。Agent接口为 `/api/v1/agent/publish/*`，使用保存的Bearer识别账号；软件、版本历史和安装包发布沿用同一归属与数据模型，链接路径也为`/software/{id}/links`。

详见 [Agent发布说明](agent-publishing.md) 和 [Skill API](../skills/managercore-publish/references/api.md)。普通网页不扫描本机安装状态，下载按钮不代表已安装。
