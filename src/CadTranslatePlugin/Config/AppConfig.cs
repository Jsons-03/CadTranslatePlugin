using System;
using System.IO;
using System.Text;
using System.Xml.Serialization;
using System.Security.Cryptography;

namespace CadTranslatePlugin.Config
{
    /// <summary>
    /// 插件全局配置，通过 XML 持久化到用户目录。
    /// API Key 使用 DPAPI（当前用户、本机）加密后落盘，不再明文存储（D1）。
    /// 兼容旧版本明文 Key：读取到非 "DPAPI:" 前缀的值时自动当作明文并迁移加密。
    /// </summary>
    [XmlRoot("CadTranslateConfig")]
    public sealed class AppConfig
    {
        /// <summary>配置文件名（位于 %APPDATA%\CadTranslatePlugin\）</summary>
        private const string FileName = "config.xml";

        private string _apiKeyCipher = string.Empty;

        /// <summary>
        /// DeepSeek API Key（对外返回明文；序列化/反序列化时自动用 DPAPI 加解密）。
        /// </summary>
        [XmlIgnore]
        public string ApiKey
        {
            get
            {
                if (string.IsNullOrEmpty(_apiKeyCipher)) return string.Empty;
                return Dpapi.Decrypt(_apiKeyCipher);
            }
            set
            {
                _apiKeyCipher = string.IsNullOrEmpty(value) ? string.Empty : Dpapi.Encrypt(value);
            }
        }

        /// <summary>仅供 XML 序列化使用：读写加密后的 Key 密文。</summary>
        [XmlElement("ApiKey")]
        public string ApiKeyCipher
        {
            get { return _apiKeyCipher; }
            set { _apiKeyCipher = value ?? string.Empty; }
        }

        /// <summary>DeepSeek Base URL（含协议与主机，不含 /chat/completions）</summary>
        public string BaseUrl { get; set; } = "https://api.deepseek.com";

        /// <summary>模型名（deepseek-flash 或 deepseek-v4-pro）</summary>
        public string Model { get; set; } = "deepseek-flash";

        /// <summary>是否使用思考模式（对应 deepseek-v4-pro 的 thinking）</summary>
        public bool UseThinking { get; set; } = false;

        /// <summary>源语言（提示词用语）</summary>
        public string SourceLanguage { get; set; } = "中文";

        /// <summary>目标语言</summary>
        public string TargetLanguage { get; set; } = "English";

        /// <summary>温度（0~2）</summary>
        public double Temperature { get; set; } = 0.2;

        /// <summary>并发请求数（v1.16 起默认 6：单批时延主导，提高并发是主要提速手段）</summary>
        public int MaxConcurrency { get; set; } = 6;

        /// <summary>每批次合并文本条数（v1.16 起默认 60，减少请求次数、摊薄系统提示词开销）</summary>
        public int BatchSize { get; set; } = 60;

        /// <summary>失败重试次数</summary>
        public int MaxRetries { get; set; } = 3;

        /// <summary>请求超时（秒）</summary>
        public int TimeoutSeconds { get; set; } = 60;

        // ---------- 翻译引擎 ----------
        /// <summary>翻译引擎："DeepSeek"（大模型，术语提示词）或 "Baidu"（百度机器翻译，专业领域）。</summary>
        public string TranslationEngine { get; set; } = "DeepSeek";

        /// <summary>百度翻译 APP ID（fanyi-api.baidu.com 控制台获取）。</summary>
        public string BaiduAppId { get; set; } = string.Empty;

        /// <summary>百度翻译 密钥（与 APP ID 配套）。</summary>
        public string BaiduSecretKey { get; set; } = string.Empty;

        /// <summary>百度翻译 垂直领域代码（如 mechanics 机械）；空 = 通用领域。需开通对应垂直领域服务。</summary>
        public string BaiduDomain { get; set; } = "";

        // ---------- 过滤规则 ----------
        /// <summary>是否跳过纯数字文本</summary>
        public bool SkipNumericOnly { get; set; } = true;

        /// <summary>是否跳过纯符号文本</summary>
        public bool SkipSymbolOnly { get; set; } = true;

        /// <summary>要翻译的图层白名单（空 = 全部图层）</summary>
        public string LayerWhitelist { get; set; } = string.Empty;

        /// <summary>要排除的图层黑名单（分号分隔）</summary>
        public string LayerBlacklist { get; set; } = string.Empty;

        /// <summary>要翻译的块名白名单（空 = 全部块）</summary>
        public string BlockWhitelist { get; set; } = string.Empty;

        /// <summary>自定义跳过正则（分号分隔）</summary>
        public string SkipRegex { get; set; } = string.Empty;

        // ---------- 对象开关 ----------
        public bool TranslateText { get; set; } = true;
        public bool TranslateMText { get; set; } = true;
        public bool TranslateDimension { get; set; } = true;
        public bool TranslateAttribute { get; set; } = true;
        public bool TranslateTable { get; set; } = true;

        /// <summary>是否把表头（第一行）也翻译</summary>
        public bool TranslateTableHeader { get; set; } = true;

        /// <summary>翻译前是否弹出预览确认</summary>
        public bool ShowPreview { get; set; } = true;

        /// <summary>完成后是否自动缩放显示已修改实体</summary>
        public bool ZoomToModified { get; set; } = true;

        /// <summary>回写时是否自动排版适配（按译文/原文显示宽度缩放字宽，避免文字重叠）</summary>
        public bool AutoFitLayout { get; set; } = true;

        /// <summary>是否在提示词中要求译文尽量精简、不超出原文宽度（对短标注/图框字段生效）</summary>
        public bool CompactTranslation { get; set; } = true;

        /// <summary>排版适配时允许的最大字宽缩放比（译文宽于原文时的压缩上限，如 0.5 表示至少缩到一半宽度）</summary>
        public double FitMaxShrink { get; set; } = 0.4;

        /// <summary>
        /// 排版适配时的最小字高比例（v1.17）：译文过长时先按字高缩，最低保持原文的该比例（默认 0.75），
        /// 剩余超出部分再压缩字宽。0.75 表示字高最多缩到原来的 75%。
        /// </summary>
        public double FitMinHeightRatio { get; set; } = 0.75;

        /// <summary>
        /// 字体映射开关（v1.18）：目标语言非中文时，把中文/宋体类文字样式替换为西文字体，改善英文观感与缺字。
        /// 只替换被翻译的实体（新建独立样式，不改原样式）。
        /// </summary>
        public bool UseFontMapping { get; set; } = true;

        /// <summary>
        /// 字体映射表（v1.18）：格式 "匹配关键词=目标字体"，多条用分号分隔，关键词可写中文字体名或字体文件名，大小写不敏感。
        /// 默认：宋体/仿宋/黑体及常见 SHX 大字体 → Arial。
        /// </summary>
        public string FontMapping { get; set; } =
            "宋体=Arial;SimSun=Arial;simsun.ttf=Arial;仿宋=Arial;FangSong=Arial;fangsong.ttf=Arial;" +
            "黑体=Arial;SimHei=Arial;simhei.ttf=Arial;gbcbig.shx=Arial;hztxt.shx=Arial;txt.shx=Arial";

        /// <summary>
        /// 增量翻译（v1.19）：图纸旁保存“图元句柄 → 译文”记录，再次翻译时已译条目直接跳过。
        /// 仅在图纸已保存为 .dwg 后生效。
        /// </summary>
        public bool UseIncremental { get; set; } = true;

        /// <summary>重翻已翻译项（v1.19）：勾选后忽略增量记录，强制全部重新翻译。</summary>
        public bool RetranslateExisting { get; set; }

        // ---------- 高级优化开关（v4 新增） ----------

        /// <summary>单位/材料牌号/规格代号二次校验（A3）：译文不得丢失数字、单位与材料规格，丢失则自动回填</summary>
        public bool GuardSpecTokens { get; set; } = true;

        /// <summary>本地翻译缓存（D2）：相同原文+模型+语言组合只请求一次，重复命中直接取缓存</summary>
        public bool UseTranslationCache { get; set; } = true;

        /// <summary>精确包围盒适配（B1）：用实体真实几何包围盒宽度而非字符估算做排版适配</summary>
        public bool UseGeomExtentsFit { get; set; } = true;

        /// <summary>超大图分块数（D5）：提取时每批打开实体数，超过则分批提交，降低超大图内存峰值</summary>
        public int ChunkSize { get; set; } = 800;

        // ---------- C1 并发限流与队列 ----------

        /// <summary>每秒最大请求数（RPS 限流）：避免突发请求触发 DeepSeek 429 限流。0=不限制。</summary>
        public int MaxRequestsPerSecond { get; set; } = 5;

        /// <summary>请求间最小间隔（毫秒）：即使并发数较高，也保证每次请求间隔不小于该值，防止打爆速率限制。0=不限制。</summary>
        public int MinRequestIntervalMs { get; set; } = 200;

        // ---------- A1 上下文分组翻译 ----------

        /// <summary>上下文分组翻译（A1）：按块名/图层/表格语义把相关文本成组送模型，提升术语与语境一致性。</summary>
        public bool UseContextGrouping { get; set; } = true;

        // ---------- C5 内置专业术语库（方案C） ----------

        /// <summary>启用的内置术语库键，分号分隔（如 "common;rotary-kiln"）。空 = 全部内置库禁用，仅用用户库。</summary>
        public string EnabledTermSets { get; set; } = "common;rotary-kiln";

        /// <summary>后置强制替换：模型返回后，用术语库对残留中文术语做确定性替换，保证术语 100% 命中。</summary>
        public bool ForceTermReplace { get; set; } = true;

        // ---------- 持久化 ----------
        public static string ConfigDirectory
        {
            get
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "CadTranslatePlugin");
                return dir;
            }
        }

        public static string ConfigFilePath => Path.Combine(ConfigDirectory, FileName);

        /// <summary>加载配置；不存在或损坏时返回默认配置。</summary>
        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    var ser = new XmlSerializer(typeof(AppConfig));
                    using (var fs = File.OpenRead(ConfigFilePath))
                    {
                        var cfg = ser.Deserialize(fs) as AppConfig;
                        if (cfg != null) return cfg;
                    }
                }
            }
            catch (Exception)
            {
                // 配置损坏则回退默认值，不阻断插件加载
            }
            return new AppConfig();
        }

        /// <summary>保存配置到磁盘（目录不存在则创建）。</summary>
        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDirectory);
                var ser = new XmlSerializer(typeof(AppConfig));
                var settings = new System.Xml.XmlWriterSettings
                {
                    Encoding = new UTF8Encoding(false),
                    Indent = true
                };
                using (var writer = System.Xml.XmlWriter.Create(ConfigFilePath, settings))
                {
                    ser.Serialize(writer, this);
                }
            }
            catch (Exception)
            {
                // 保存失败不影响运行；可由 UI 提示
            }
        }

        /// <summary>
        /// DPAPI 加密工具：使用当前 Windows 用户凭据加密/解密（无需额外密钥、可跨进程）。
        /// 密文格式："DPAPI:" + Base64(Protect(Unicode))。
        /// 兼容旧版明文 Key：加密时遇到不带 "DPAPI:" 前缀的输入按明文处理；解密失败按明文原样返回。
        /// </summary>
        private static class Dpapi
        {
            private const string Prefix = "DPAPI:";

            public static string Encrypt(string plain)
            {
                if (string.IsNullOrEmpty(plain)) return string.Empty;
                if (plain.StartsWith(Prefix, StringComparison.Ordinal)) return plain; // 已是密文
                try
                {
                    var bytes = Encoding.Unicode.GetBytes(plain);
                    var protectedData = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                    return Prefix + Convert.ToBase64String(protectedData);
                }
                catch (Exception)
                {
                    // 加密失败（罕见）：退回明文，保证可用性
                    return plain;
                }
            }

            public static string Decrypt(string cipher)
            {
                if (string.IsNullOrEmpty(cipher)) return string.Empty;
                if (!cipher.StartsWith(Prefix, StringComparison.Ordinal))
                    return cipher; // 旧版明文，原样返回（由 Save 时自动迁移加密）

                var b64 = cipher.Substring(Prefix.Length);
                try
                {
                    var protectedData = Convert.FromBase64String(b64);
                    var bytes = ProtectedData.Unprotect(protectedData, null, DataProtectionScope.CurrentUser);
                    return Encoding.Unicode.GetString(bytes);
                }
                catch (Exception)
                {
                    // 解密失败（密钥环境变化等）：返回空，避免抛异常阻断加载
                    return string.Empty;
                }
            }
        }
    }
}
