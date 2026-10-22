# 开发者个人资料（0.7.0）

在开发者后台的账号设置编辑资料，使用当前登录账号，无需CSRF预请求。登录用户名用于登录，昵称用于页面和市场展示，两者相互独立。昵称可留空，显示名称回退为用户名。

| 方法/路径 | 行为 |
| --- | --- |
| `GET /api/v1/account/me` | 原id/username字段继续保留，附带完整个人资料 |
| `GET /api/v1/account/profile` | 读取当前账号完整资料 |
| `PATCH /api/v1/account/profile` | JSON保存昵称、简介、联系邮箱和个人网站 |
| `POST /api/v1/account/avatar` | multipart文件字段avatar，上传头像 |
| `DELETE /api/v1/account/avatar` | 移除头像，恢复默认字母头像 |
| `GET /api/v1/developers/{id}/avatar?v=revision` | 市场可匿名读取头像图片，无头像404 |

资料接口响应为`{id,username,nickname,displayName,bio,contactEmail,website,avatarUrl}`，无头像时avatarUrl为null。PATCH传入`{nickname,bio,contactEmail,website}`，保存结果返回相同响应。文本两端空白会去除；昵称最多40字、简介500字、联系邮箱200字、网站500字，网站可空或完整HTTP(S)地址。联系邮箱仅作资料，不需要验证邮件。

头像支持PNG/JPEG/GIF/WebP，实际图片类型由文件头识别，单张最多5 MiB。上传与删除返回更新后的完整资料；每次替换生成新的avatarUrl版本，页面及时显示新图。资料和头像更新分别操作，不会互相清空。旧账号首次读取使用默认值，不创建空记录。

应用市场保持publisher为名称字符串，内容使用displayName，新增publisherId和publisherAvatarUrl；不在公开目录返回联系邮箱等私有字段。软件ID、归属、登录密码、Cookie和长期Agent连接均不受个人资料更新影响。

头像BLOB与资料保存在新增DeveloperProfiles表中，备份整个数据目录即可包含头像；无需另外备份网页静态目录或上传目录。升级迁移保留原账号和应用记录。
