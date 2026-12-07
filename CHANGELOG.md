# v1.19
- 新增：增量翻译。图纸旁生成 `<图名>.dwg.translate.tsv`，按图元句柄记录译文；再次翻译同一张图时已译条目直接跳过，不消耗 API 额度。
  - 开关：`config.xml` 中 `UseIncremental`（默认 true）
  - 全部重翻：`RetranslateExisting` 设为 true
- 新增：运行日志落盘，`%APPDATA%\CadTranslatePlugin\logs\plugin-YYYYMMDD.log`（单文件 5MB 上限，保留 7 天）
- 新增：命令 `CADTDIAG` 与面板“诊断”按钮，一键生成诊断包 zip 到桌面（环境信息 / 脱敏配置 / 最近日志 / 缓存与术语条数），密钥自动打码

# v1.18
- 表格（Table）单元格适配：列宽自适应、字号按单元格缩到 0.75 倍，默认置中不溢出
- 字体映射：宋体 / 仿宋 / 黑体 及常见 SHX 大字体自动映射为 Arial，独立样式 `TRANS_Arial` 不污染原图样式
- 新增目标语言：Português (Brasil) 巴西葡语，内置 156 条中→巴葡真实术语库
- 配置项：`UseFontMapping`、`FontMapping`、`FitMinHeightRatio`

# v1.17
- 修复译文“字体太大盖住图纸”：先按原文字宽测宽，再写文字；单行逐级压缩字高至 0.75 倍，再压宽度因子
- 多行文字（MTEXT）按原文宽度设自动换行，避免长句横向溢出
- 提示词强化“短译法”，图纸术语默认使用缩写（Assy / Qty / Dia / Mat / Ref / Typ）

# v1.16.1
- 修复“设置 → 过滤规则”页标签列被截断（固定列宽改自动列宽）

# v1.16
- 提速：按批分组并行（默认并发 6）、术语按批裁剪、请求二分降级、字体度量缓存
- 翻译缓存落盘复用（`translation_cache.tsv`）
- 默认批次 60 条，百度 / DeepSeek 双引擎限流可配

# v1.15
- 修复“全图翻译漏文字”：遍历模型空间 + 全部布局 + 块定义递归，覆盖属性块、标注、表格
