# PawlyCAT CLI 使用指南

在终端里管理翻译项目、导入和导出文档、写入译文，以及查询和维护翻译记忆库（TM）与术语库（TB）。这些命令直接操作本机数据，可以离线运行。

[开始使用](#开始使用) · [走一遍翻译流程](#走一遍翻译流程) · [命令速查](#命令速查) · [脚本与数据目录](#脚本与数据目录)

## 开始使用

Windows 预览版在应用安装目录中附带 `pawlycat-cli.exe`。在 PowerShell 中运行以下命令。如果安装时选择了其他目录，请替换路径。

```powershell
$cli = Join-Path $env:LOCALAPPDATA 'Programs\PawlyCAT\pawlycat-cli.exe'
& $cli --help
```

从源码运行时，在仓库根目录使用 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。下文的 `& $cli` 可替换成 `dotnet run --project src/PawlyCAT.Cli --`，其后的参数照写。

```powershell
dotnet run --project src/PawlyCAT.Cli -- --help
```

## 走一遍翻译流程

在 PowerShell 里按顺序运行下面的示例。示例用临时目录里的数据库和一行文本，导出的译文也放在这个目录。

```powershell
$demo = Join-Path ([IO.Path]::GetTempPath()) ('pawlycat-demo-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $demo | Out-Null
$db = Join-Path $demo 'projects.db'
$sourceFile = Join-Path $demo 'source.txt'
$outputFile = Join-Path $demo 'translated.txt'
Set-Content -LiteralPath $sourceFile -Value 'Good morning.' -Encoding ascii

$project = & $cli project create --name 'CLI 示例' --source en --target es --db $db --json | ConvertFrom-Json
$projectId = $project.data.id

$import = & $cli document import --project $projectId --file $sourceFile --db $db --json | ConvertFrom-Json
$documentId = $import.data.document.id

$segments = & $cli segment list --doc $documentId --db $db --json | ConvertFrom-Json
$segmentId = $segments.data[0].id
& $cli segment confirm $segmentId --target 'Buenos días.' --db $db

& $cli document export $documentId --out $outputFile --db $db
Get-Content -LiteralPath $outputFile -Encoding utf8
```

用 `segment update <句段 ID> --target <译文> --status Draft` 可以先保存草稿。确认译文时使用 `segment confirm`，启用了“确认时同步”的项目记忆库会收录译文。处理带内联标签的文件时，`segment list --json` 返回的原文可能含有 `<g>` 或 `<x/>` 标记。组装译文时保留相应的成对标签、ID 和占位符。

## 命令速查

以下命令省略了程序名。尖括号里的内容要换成实际值，方括号里的参数可选。ID 可以从相应的 `list --json` 输出中取得。

| 操作 | 命令 |
| --- | --- |
| 列出、新建项目 | `project list` · `project create --name <名称> --source <源语言> --target <目标语言>` |
| 打开、删除项目 | `project open <项目 ID>` · `project delete <项目 ID>` |
| 查看项目及挂载的库 | `project settings get <项目 ID>` |
| 更新项目名称与库挂载 | `project settings update <项目 ID> --name <名称> --tm-mounts <JSON 数组> --tb-mounts <JSON 数组> [--desc <说明>]` |
| 导入、列出文档 | `document import --project <项目 ID> --file <输入路径>` · `document list --project <项目 ID>` |
| 导出、删除文档 | `document export <文档 ID> --out <输出路径>` · `document delete <文档 ID>` |
| 列出、编辑句段 | `segment list --doc <文档 ID>` · `segment update <句段 ID> --target <译文> [--status <状态>]` |
| 确认译文 | `segment confirm <句段 ID> [--target <译文>]` |
| 搜索翻译记忆 | `tm search --text <原文> --source <源语言> --target <目标语言> [--min <最低百分比>] [--limit <条数>]` |
| 添加翻译记忆 | `tm add --source <源语言> --target <目标语言> --src-text <原文> --tgt-text <译文> [--library <库 ID>]` |
| 匹配术语 | `tb match --text <原文> --source <源语言> --target <目标语言> [--limit <条数>]` |
| 添加或更新术语 | `tb upsert --source <源语言> --target <目标语言> --src-term <原术语> --tgt-term <译名> [--library <库 ID>]` |
| 列出、删除库条目 | `tm list [--query <关键词>]` · `tb list [--query <关键词>]` · `tm delete <条目 ID>` · `tb delete <条目 ID>` |

`segment update` 接受 `Draft`、`Translated`、`Confirmed`。要确认译文并按项目规则写入记忆库，使用 `segment confirm`。搜索翻译记忆时可用 `--min` 指定 `0` 到 `100` 的匹配门槛，默认 `50`。`tm search` 和 `tb match` 支持按 `--project <项目 ID>`、`--library <库 ID>` 或 `--libraries <JSON 数组>` 限定查询范围。

### 导入与导出库包

`tm library` 和 `tb library` 都支持 `list`、`create`、`update`、`delete`、`import` 与 `export`。例如，沿用上面示例的数据库，导出一份翻译记忆库：

```powershell
& $cli tm library list --db $db --json
$libraryId = Read-Host '输入要导出的翻译记忆库 ID'
$package = Join-Path $demo 'memory.pawlytm.json'
& $cli tm library export $libraryId --out $package --db $db
```

在另一台电脑上运行 `tm library import --file <文件路径> [--name <库名称>]` 即可导入。术语库对应 `tb library import`、`tb library export` 和 `.pawlytb.json` 库包。手头是 TMX 或 MultiTerm XML 时，可以先用官网下载页的独立转换工具生成库包。[下载转换工具](https://pawlycat.top/download.html)

### 为项目选择库

`project create` 可传入 `--tm-mounts` 和 `--tb-mounts`。省略时使用默认库，传入 `[]` 则表示该类库留空。`project settings update` 接收两份完整的挂载数组。先用 `project settings get` 查看现有挂载，再保留仍需使用的库。

- TM 挂载对象示例 `{"libraryId":"实际库 ID","isEnabled":true,"syncOnConfirm":true,"priority":0}`。
- TB 挂载对象示例 `{"libraryId":"实际库 ID","isEnabled":true,"autoSync":true,"priority":0}`。

## 脚本与数据目录

| 参数 | 用法 |
| --- | --- |
| `--json` | 将结果输出为 JSON。成功结果从标准输出读取，数据在 `data` 字段。失败结果从标准错误读取，详情在 `error` 字段。 |
| `--db <路径>` | 指定项目与文档数据库。Windows 默认位置为 `%LOCALAPPDATA%\PawlyCAT\pawlycat.db`。 |
| `--tm-db <路径>` | 指定翻译记忆数据库。省略时使用项目数据库同目录下的 `pawlycat-tm.db`。 |
| `--tb-db <路径>` | 指定术语数据库。省略时使用翻译记忆数据库同目录下的 `pawlycat-tb.db`。 |

脚本可用 `$LASTEXITCODE` 判断 PowerShell 中的命令结果。`0` 表示成功，`1` 表示执行失败，`2` 表示用法或参数有误。运行下一条命令前检查退出码，再从 JSON 中读出 ID 或其他结果。

重复运行同一套脚本时，请使用相同的数据库路径。三个数据库需要使用不同文件。操作正式项目时，先确认路径和 ID，执行删除或批量写入前可从桌面设置备份数据。路径或文本含空格时请用引号包住。

[返回项目首页](README.md) · [桌面端入门教程](https://pawlycat.top/docs.html)
