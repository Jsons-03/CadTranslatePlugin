# CAD 一键翻译插件（CadTranslatePlugin）

AutoCAD 图纸一键翻译工具：把图纸里的文字、属性块、标注、表格单元格一次性翻成目标语言，并自动适配字号与字宽，保证译文不盖图、不溢出表格。

- 适用环境：Windows 64 位 + AutoCAD 2018 ~ 2024（主力验证版本 AutoCAD 2022）
- 翻译引擎：百度翻译（默认，稳定、额度便宜）/ DeepSeek（大模型，长句与行业术语更准）
- 目标语言：中文、English、Español、Português (Brasil)
- 分发方式：AutoCAD ApplicationPlugins bundle，安装即用，不需要管理员权限

## 下载与安装

1. 打开本仓库 **Releases** 页，下载最新的 `CadTranslatePlugin_vX.Y.zip`
2. 解压到一个临时目录
3. **关闭 AutoCAD**，双击 `install.cmd`
4. 打开 AutoCAD，命令行输入 `CADTR` 打开翻译面板

`install.cmd` 会把 bundle 安装到：

```
%APPDATA%\Autodesk\ApplicationPlugins\CadTranslatePlugin.bundle
```

若已安装旧版本，脚本会先整目录备份为 `CadTranslatePlugin.bundle.bak_日期_时间`，再覆盖安装。

## 主要命令

| 命令 | 作用 |
|---|---|
| `CADTR` / `CADTRANSLATE` | 打开翻译主面板（全图翻译 / 翻译选中对象 / 补翻 / 撤销 / 学习修正） |
| `CADTSETUP` | 直接打开设置对话框 |
| `CADTDIAG` | 一键生成诊断包（桌面 zip，密钥已脱敏），发给技术支持即可定位问题 |

主面板快捷键 `Ctrl+Enter` = 开始翻译全图。

## 功能要点

- **全图覆盖**：模型空间 + 全部布局 + 块定义递归，覆盖单行文字、多行文字、属性块、标注、表格单元格
- **不盖图**：先量原文字宽再写译文；超宽时先逐级缩字高（最低 0.75 倍），再压宽度因子；MTEXT 按原文宽度自动换行
- **表格适配**：单元格按列宽 + 0.75 倍字号自适应，默认保持对齐方式不溢出
- **字体映射**：宋体 / 仿宋 / 黑体 及常见 SHX 大字体自动映射为 Arial，独立生成 `TRANS_Arial` 样式，不改动原图样式
- **术语库**：内置回转窑 / 烘干 / 炭化 / 输送 / 电气等真实行业术语（中英、中西、中巴葡），翻译前强制替换，保证术语统一
- **增量翻译**：图纸旁保存 `<图名>.dwg.translate.tsv`（按图元句柄记录译文），同一张图二次翻译直接跳过已译条目，不重复消耗额度
- **速度**：分组并行 + 二分降级 + 翻译缓存落盘，常见 A1 图纸千条文字分钟级完成
- **可回滚**：每轮翻译记录原文字、字高、宽度因子、文字样式，支持“撤销上次翻译”
- **日志与诊断**：面板每条日志同步落盘 `%APPDATA%\CadTranslatePlugin\logs\`，出问题一条 `CADTDIAG` 就能把环境、脱敏配置、日志打包

## 文件与配置位置

| 内容 | 路径 |
|---|---|
| 插件安装目录 | `%APPDATA%\Autodesk\ApplicationPlugins\CadTranslatePlugin.bundle\` |
| 配置 | `%APPDATA%\CadTranslatePlugin\config.xml` |
| 自定义术语库 | `%APPDATA%\CadTranslatePlugin\terminology.tsv` |
| 翻译缓存 | `%APPDATA%\CadTranslatePlugin\translation_cache.tsv` |
| 运行日志 | `%APPDATA%\CadTranslatePlugin\logs\plugin-YYYYMMDD.log` |
| 授权文件 | `%APPDATA%\CadTranslatePlugin\license.lic`（激活后生成） |

`config.xml` 常用项（修改前请先关闭 AutoCAD）：

| 字段 | 说明 | 默认 |
|---|---|---|
| `TranslationEngine` | `Baidu` 或 `DeepSeek` | Baidu |
| `TargetLanguage` | 目标语言 | 中文 |
| `MaxConcurrency` | 并发批数，越高越快、越易触发限流 | 6 |
| `BatchSize` | 每批送翻条数 | 60 |
| `MaxRequestsPerSecond` | 每秒请求上限（百度免费额度建议 5） | 5 |
| `ShowPreview` | 翻译前是否弹预览确认 | true |
| `UseGeomExtentsFit` | 是否按原文字宽自适应缩放 | true |
| `FitMinHeightRatio` | 允许缩到的最小字高比例 | 0.75 |
| `UseFontMapping` | 是否启用字体映射 | true |
| `UseIncremental` | 是否启用增量翻译 | true |
| `RetranslateExisting` | 是否忽略记录强制全翻 | false |

> 术语库、缓存、密钥都保存在用户目录，仓库与安装包里不带任何密钥或个人数据。

## 授权与试用

- 首次安装自动进入 **30 天免费试用**
- 试用结束后需激活：面板 / `CADTSETUP` 里显示**本机机器码**，把机器码发给销售方换取激活码（离线 RSA 签名，无需联网）
- 授权绑定单机；换机需重新申请

## 源码与编译

源码在 `src/CadTranslatePlugin/`（C# / WinForms / .NET Framework 4.8 / x64，零第三方依赖）。

编译需要本机安装 **AutoCAD 2022**（提供 AcMgd / AcDbMgd / AcCoreMgd 托管 API，受 Autodesk 授权约束，因此不随仓库分发）：

```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" `
  "src\CadTranslatePlugin\CadTranslatePlugin.csproj" /t:Rebuild /p:Configuration=Release `
  /p:AcadRootDir="<AutoCAD 安装目录>\x64\acad\PF\Root"
```

产物 `bin\Release\CadTranslatePlugin.dll`，替换到 bundle 的 `Contents\Windows\` 下、重启 AutoCAD 即生效。

发版方式：改 `Properties\AssemblyInfo.cs` 版本号 → 编译 → 把 bundle 打包成 `CadTranslatePlugin_vX.Y.zip` → 在本仓库打 tag 并上传 Release 附件 → 同步更新 `CHANGELOG.md`。

## 常见问题

- **输入 CADTR 提示未知命令**：说明 bundle 未加载。确认 `%APPDATA%\Autodesk\ApplicationPlugins\CadTranslatePlugin.bundle\PackageContents.xml` 存在；插件被 AutoCAD “安全加载”拦截时，在 `OPTIONS → 文件 → 受信任的位置` 里加入该目录
- **翻译没反应 / 只翻了几条**：看面板日志红字；百度引擎多为 AppId/密钥未配或额度用尽，DeepSeek 多为 Key 无效
- **译文盖住图纸**：确认 `UseGeomExtentsFit=true`；个别超长句子可开启预览后手工改短
- **同一张图第二次翻译很快但没变化**：这是增量翻译生效，属预期行为；要全翻请把 `RetranslateExisting` 设为 true
- **换电脑 / 重装系统后要求激活**：机器码随硬件变化，需重新申请激活码

## 目录结构

```
├─ README.md
├─ CHANGELOG.md
├─ install.cmd                # 客户安装脚本
├─ docs/                      # 使用说明书 PDF、功能框架文档
├─ src/CadTranslatePlugin/    # 插件源码（不含 AutoLISP / SDK 库）
└─ releases/v1.19/           # 发布版安装包（同时上传到 GitHub Releases）
```
