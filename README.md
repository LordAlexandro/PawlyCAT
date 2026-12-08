<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/PawlyCAT.Desktop/Assets/Brand/pawlycat-wordmark-hd-dark.png">
    <img src="src/PawlyCAT.Desktop/Assets/Brand/pawlycat-wordmark-hd.png" alt="PawlyCAT" width="380">
  </picture>
  <p><strong>轻便、快捷、AI 友好的桌面翻译工作台</strong></p>
  <p><a href="https://pawlycat.top/download.html">下载 Windows 预览版</a> · <a href="https://pawlycat.top/docs.html">新手教程</a> · <a href="CLI.md">CLI 使用指南</a> · <a href="https://pawlycat.top/">官网</a></p>
</div>

PawlyCAT 帮你把文档、翻译记忆和术语库放在同一个工作台里。从导入文件开始，逐段翻译、确认和导出。项目保存在本机，可离线工作。

## 你可以用它做什么

| 功能 | 适用场景 |
| --- | --- |
| 文档翻译 | 处理 Word、Excel、PowerPoint、字幕及常见本地化文件 |
| 翻译记忆与术语 | 复用已确认的译文，在翻译时查看匹配词条 |
| 词库迁移 | 用独立转换工具将 TMX 和 MultiTerm XML 转成可导入的库包 |
| PawlyAgent | 按需接入自己的模型服务，在工作台内获取翻译建议 |

桌面端提供简体中文、English 和 Español。Windows 安装包自带运行环境。

## 官网服务

官网提供 Windows 安装包和入门指南。登录账号后可使用 10 MB 云空间保存翻译工作量，并在网页或桌面端管理客户端加密的模型 API 凭证。[管理我的账号](https://pawlycat.top/account.html)

## 从源码运行

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
dotnet run --project src/PawlyCAT.Desktop
```

运行桌面端与核心库测试。

```powershell
dotnet test PawlyCAT.slnx
```
