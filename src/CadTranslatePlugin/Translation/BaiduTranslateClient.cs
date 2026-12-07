using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CadTranslatePlugin.Config;

namespace CadTranslatePlugin.Translation
{
    /// <summary>
    /// 百度翻译客户端（通用文本翻译 API）。
    ///  - 通用接口：https://fanyi-api.baidu.com/api/trans/vip/translate
    ///  - 垂直领域接口：https://fanyi-api.baidu.com/api/trans/vip/fieldtranslate（需开通，domain 如 mechanics 机械）
    /// 签名：sign = MD5(appid + q + salt + 密钥)，32 位小写；q 为 UTF-8 原文（签名用未编码原文）。
    /// 说明：百度为标准机器翻译（无术语提示词），专业术语一致性由上层"后置强制替换"保证；
    ///       本类只负责把文本送到百度并解析回 原文→译文 映射。
    /// </summary>
    public sealed class BaiduTranslateClient : ITranslationEngine
    {
        private const string BaseUrl = "https://fanyi-api.baidu.com/api/trans/vip/";

        private readonly AppConfig _config;
        private readonly HttpClient _http;
        private readonly RateLimiter _limiter;
        /// <summary>v1.16：批次并发闸门（原来批次是 for 循环串行，且强制 1 秒间隔，最慢就在这里）。</summary>
        private readonly SemaphoreSlim _sem;

        public BaiduTranslateClient(AppConfig config)
        {
            _config = config ?? new AppConfig();
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds) };
            // v1.16：改为尊重配置。原实现强制“每秒最多 1 次、间隔 ≥1000ms”，
            // 导致 800 条文本即便能批量也要跑几分钟；百度高级版 QPS 通常 10，
            // 标准版 QPS=1 时如出现 54003 限流，把“每秒请求数”调回 1 即可。
            var maxRps = _config.MaxRequestsPerSecond <= 0 ? 3 : _config.MaxRequestsPerSecond;
            var minInterval = Math.Max(_config.MinRequestIntervalMs, 0);
            _limiter = new RateLimiter(maxRps, minInterval);
            _sem = new SemaphoreSlim(Math.Max(1, _config.MaxConcurrency));
        }

        /// <summary>批量翻译：分批 → 换行拼接 → 翻译 → 按行拆回。行数不符时回退逐条翻译。</summary>
        public async Task<Dictionary<string, string>> TranslateAsync(
            IList<string> texts, IProgress<string> progress, CancellationToken token, string contextGroup = null)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (texts == null || texts.Count == 0) return result;

            // 去重
            var unique = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in texts)
            {
                token.ThrowIfCancellationRequested();
                var key = t.Trim();
                if (string.IsNullOrEmpty(key)) continue;
                if (seen.Add(key)) unique.Add(key);
            }

            // 分批：按 UTF-8 字节预算控制每次请求的 q 大小。
            // 百度标准版 q 上限约 6000 字节；取 5000 字节预算，既充分利用单次请求容量
            // 减少请求次数（QPS=1 下请求越少越快），又留有余量避免 54003 长度错误。
            const int maxBytesPerRequest = 5000;
            var batches = new List<List<string>>();
            var cur = new List<string>();
            var curBytes = 0;
            foreach (var t in unique)
            {
                var byteLen = Encoding.UTF8.GetByteCount(t);
                if (cur.Count > 0 && curBytes + byteLen > maxBytesPerRequest)
                {
                    batches.Add(cur);
                    cur = new List<string>();
                    curBytes = 0;
                }
                cur.Add(t);
                curBytes += byteLen;
            }
            if (cur.Count > 0) batches.Add(cur);

            // v1.16：批次并发执行（原为串行 for + 强制 1 秒间隔）。并发上限由 _sem 统一约束，
            // 实际请求速率仍受 RateLimiter 控制，不会突破配置的每秒请求数。
            var tasks = new List<Task>();
            for (var b = 0; b < batches.Count; b++)
            {
                var index = b;
                var batch = batches[b];
                tasks.Add(Task.Run(async () =>
                {
                    token.ThrowIfCancellationRequested();
                    await _sem.WaitAsync(token);
                    try
                    {
                        var map = await TranslateBatchWithRetryAsync(batch, token);
                        lock (result)
                        {
                            foreach (var kv in map) result[kv.Key] = kv.Value;
                        }
                    }
                    finally
                    {
                        _sem.Release();
                        progress?.Report($"百度批次 {index + 1}/{batches.Count} 完成");
                    }
                }, token));
            }
            await Task.WhenAll(tasks);
            return result;
        }

        /// <summary>
        /// 批量翻译一批文本：优先按行拼接批量请求（大幅减少请求次数、提升速度）；
        /// 若整批失败或返回行数与批次不符（如某条原文含换行/特殊字符），
        /// v1.16 改为“二分拆分”定位问题条目，避免原来一次性降级逐条造成的请求数爆炸；
        /// 单条仍失败只置空、不影响其它条目，由上层标记后可用“补翻失败项”重试。
        /// </summary>
        private async Task<Dictionary<string, string>> TranslateBatchWithRetryAsync(List<string> batch, CancellationToken token)
        {
            try
            {
                var q = string.Join("\n", batch);
                var dst = await CallBaiduAsync(q, token);

                var lines = dst.Split('\n');
                if (lines.Length == batch.Count)
                {
                    var map = new Dictionary<string, string>(StringComparer.Ordinal);
                    for (var i = 0; i < batch.Count; i++)
                    {
                        map[batch[i]] = lines[i].TrimEnd('\r');
                    }
                    return map;
                }
                // 行数不符（如某条原文含换行被百度拆成多行）→ 二分拆分
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // 批量失败 → 二分拆分
            }

            // 单条：直接整段取译文，不再校验行数（原文自带换行时行数天然不符）
            if (batch.Count <= 1)
            {
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                if (batch.Count == 0) return result;
                var t = batch[0];
                var retries = Math.Max(_config.MaxRetries, 1);
                string one = null;
                for (var attempt = 0; attempt <= retries; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        one = await CallBaiduAsync(t, token);
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        if (attempt < retries)
                        {
                            try { await Task.Delay(1000, token); }
                            catch (OperationCanceledException) { throw; }
                        }
                    }
                }
                result[t] = one ?? string.Empty;
                return result;
            }

            var mid = batch.Count / 2;
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            var left = await TranslateBatchWithRetryAsync(batch.GetRange(0, mid), token);
            foreach (var kv in left) merged[kv.Key] = kv.Value;
            var right = await TranslateBatchWithRetryAsync(batch.GetRange(mid, batch.Count - mid), token);
            foreach (var kv in right) merged[kv.Key] = kv.Value;
            return merged;
        }

        /// <summary>单次调用百度接口，返回译文文本（dst）。失败抛异常。配置了专业领域时优先垂直领域、失败自动回退通用。</summary>
        private async Task<string> CallBaiduAsync(string q, CancellationToken token)
        {
            var from = ToBaiduLang(_config.SourceLanguage) ?? "auto";
            var to = ToBaiduLang(_config.TargetLanguage) ?? "en";

            var domain = (_config.BaiduDomain ?? string.Empty).Trim();

            if (!string.IsNullOrEmpty(domain))
            {
                try { return await CallEndpointAsync("fieldtranslate", q, from, to, domain, token); }
                catch (Exception) { /* 垂直领域未开通/出错 → 回退通用翻译 */ }
            }
            return await CallEndpointAsync("translate", q, from, to, null, token);
        }

        private async Task<string> CallEndpointAsync(string method, string q, string from, string to, string domain, CancellationToken token)
        {
            // C1：限流门控
            await _limiter.WaitAsync(token);

            var appid = (_config.BaiduAppId ?? string.Empty).Trim();
            var secret = (_config.BaiduSecretKey ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(appid) || string.IsNullOrEmpty(secret))
            {
                throw new InvalidOperationException("未配置百度翻译 AppID / 密钥");
            }

            var salt = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var sign = Md5Hex(appid + q + salt + secret); // 用原始 UTF-8 文本签名

            var sb = new StringBuilder();
            sb.Append("q=").Append(Uri.EscapeDataString(q));
            sb.Append("&from=").Append(Uri.EscapeDataString(from));
            sb.Append("&to=").Append(Uri.EscapeDataString(to));
            sb.Append("&appid=").Append(Uri.EscapeDataString(appid));
            sb.Append("&salt=").Append(Uri.EscapeDataString(salt));
            sb.Append("&sign=").Append(sign);
            if (!string.IsNullOrEmpty(domain))
            {
                sb.Append("&domain=").Append(Uri.EscapeDataString(domain));
            }

            var url = BaseUrl + method + "?" + sb.ToString();
            using (var resp = await _http.GetAsync(url, token))
            {
                var json = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    throw new HttpRequestException($"百度HTTP {(int)resp.StatusCode}: {Truncate(json, 300)}");
                }
                return ParseResponse(json, q);
            }
        }

        /// <summary>解析百度响应：error_code!=52000 视为失败；返回 trans_result 合并的译文（多段用 \n 连接）。</summary>
        private static string ParseResponse(string json, string q)
        {
            var obj = SimpleJsonObject.Parse(json);
            if (obj == null) throw new InvalidOperationException("百度响应无法解析: " + Truncate(json, 300));

            if (obj.TryGetValue("error_code", out var code) && code != "52000")
            {
                obj.TryGetValue("error_msg", out var msg);
                throw new InvalidOperationException(
                    $"百度翻译错误 {code}: {msg ?? "未知"}" +
                    (code == "54004" || code == "54005" ? "（AppID/密钥/额度问题）" : string.Empty));
            }

            if (!obj.TryGetValue("trans_result", out var trans) || string.IsNullOrWhiteSpace(trans))
            {
                throw new InvalidOperationException("百度响应缺少 trans_result");
            }

            var dst = new StringBuilder();
            var items = SimpleJsonArray.ParseObjects(trans);
            for (var i = 0; i < items.Count; i++)
            {
                var item = SimpleJsonObject.Parse(items[i]);
                if (item != null && item.TryGetValue("dst", out var d))
                {
                    if (dst.Length > 0) dst.Append('\n');
                    dst.Append(d ?? string.Empty);
                }
            }
            if (dst.Length == 0)
            {
                throw new InvalidOperationException("百度翻译未返回译文");
            }
            return dst.ToString();
        }

        /// <summary>显示语言名 → 百度语种代码。</summary>
        private static string ToBaiduLang(string display)
        {
            switch ((display ?? string.Empty).Trim())
            {
                case "中文": return "zh";
                case "English": return "en";
                case "Русский": return "ru";
                case "Français": return "fra";
                case "Español": return "spa";
                case "日本語": return "jp";
                case "한국어": return "kor";
                case "Deutsch": return "de";
                case "Italiano": return "it";
                case "Português": return "pt";
                case "Português (Brasil)": return "pt";
                case "Portuguese (Brazil)": return "pt";
                default: return null;
            }
        }

        private static string Md5Hex(string input)
        {
            using (var md5 = MD5.Create())
            {
                var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(input));
                var sb = new StringBuilder(32);
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string Truncate(string s, int n)
        {
            return string.IsNullOrEmpty(s) ? s : (s.Length <= n ? s : s.Substring(0, n) + "…");
        }

        public void Dispose()
        {
            _http?.Dispose();
            _sem?.Dispose();
        }

        // ------- 轻量 JSON（与 DeepSeekClient 同风格，自包含） -------
        private sealed class SimpleJsonObject : Dictionary<string, string>
        {
            public static SimpleJsonObject Parse(string json)
            {
                if (string.IsNullOrWhiteSpace(json)) return null;
                json = json.Trim();
                if (!json.StartsWith("{")) return null;
                var obj = new SimpleJsonObject();
                var i = 1; var len = json.Length;
                while (i < len)
                {
                    while (i < len && (char.IsWhiteSpace(json[i]) || json[i] == ',' || json[i] == ';')) i++;
                    if (i >= len) break;
                    if (json[i] == '}') break;
                    var key = ReadString(json, ref i);
                    if (key == null) break;
                    while (i < len && (char.IsWhiteSpace(json[i]) || json[i] == ':')) i++;
                    var value = ReadValue(json, ref i);
                    obj[key] = value ?? string.Empty;
                }
                return obj;
            }

            private static string ReadString(string s, ref int i)
            {
                if (i >= s.Length || s[i] != '"') return null;
                i++;
                var sb = new StringBuilder();
                while (i < s.Length)
                {
                    var c = s[i];
                    if (c == '"') { i++; return sb.ToString(); }
                    if (c == '\\' && i + 1 < s.Length)
                    {
                        var n = s[i + 1];
                        switch (n)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (i + 5 < s.Length && int.TryParse(s.Substring(i + 2, 4),
                                    NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                                    sb.Append((char)code);
                                i += 4;
                                break;
                            default: sb.Append(n); break;
                        }
                        i += 2;
                        continue;
                    }
                    sb.Append(c);
                    i++;
                }
                return null;
            }

            private static string ReadValue(string s, ref int i)
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i >= s.Length) return string.Empty;
                if (s[i] == '"') return ReadString(s, ref i) ?? string.Empty;
                var start = i; var depth = 0;
                while (i < s.Length)
                {
                    var ch = s[i];
                    if (ch == '{' || ch == '[') depth++;
                    else if (ch == '}' || ch == ']') { if (depth == 0) break; depth--; }
                    else if ((ch == ',' || ch == '}') && depth == 0) break;
                    i++;
                }
                return s.Substring(start, i - start).Trim();
            }
        }

        private sealed class SimpleJsonArray
        {
            /// <summary>解析顶层数组，返回每个元素的原始 JSON 字符串列表。</summary>
            public static List<string> ParseObjects(string json)
            {
                var list = new List<string>();
                if (string.IsNullOrWhiteSpace(json)) return list;
                json = json.Trim();
                if (!json.StartsWith("[")) return list;
                var i = 1; var len = json.Length;
                while (i < len)
                {
                    while (i < len && (char.IsWhiteSpace(json[i]) || json[i] == ',')) i++;
                    if (i >= len || json[i] == ']') break;
                    if (json[i] == '{')
                    {
                        var depth = 0; var start = i;
                        while (i < len)
                        {
                            if (json[i] == '{') depth++;
                            else if (json[i] == '}') { depth--; if (depth == 0) { i++; break; } }
                            i++;
                        }
                        list.Add(json.Substring(start, i - start));
                    }
                    else if (json[i] == '"')
                    {
                        var start = i; i++;
                        while (i < len)
                        {
                            if (json[i] == '\\') { i += 2; continue; }
                            if (json[i] == '"') { i++; break; }
                            i++;
                        }
                        list.Add(json.Substring(start, i - start));
                    }
                    else
                    {
                        var start = i;
                        while (i < len && json[i] != ',' && json[i] != ']') i++;
                        list.Add(json.Substring(start, i - start).Trim());
                    }
                }
                return list;
            }
        }

        /// <summary>C1：简单令牌桶 + 最小间隔 请求限流器（同 DeepSeekClient）。</summary>
        private sealed class RateLimiter
        {
            private readonly int _maxRps;
            private readonly int _minIntervalMs;
            private readonly object _lock = new object();
            private double _tokens;
            private DateTime _lastRefill = DateTime.UtcNow;
            private DateTime _lastRequest = DateTime.MinValue;

            public RateLimiter(int maxRps, int minIntervalMs)
            {
                _maxRps = maxRps;
                _minIntervalMs = minIntervalMs;
                _tokens = maxRps > 0 ? maxRps : 1;
            }

            public async Task WaitAsync(CancellationToken token)
            {
                if (_maxRps <= 0 && _minIntervalMs <= 0) return;
                var delayMs = 0;
                lock (_lock)
                {
                    var now = DateTime.UtcNow;
                    if (_maxRps > 0)
                    {
                        var elapsed = (now - _lastRefill).TotalSeconds;
                        _lastRefill = now;
                        _tokens = Math.Min(_maxRps, _tokens + elapsed * _maxRps);
                        if (_tokens < 1.0)
                        {
                            var need = (1.0 - _tokens) / _maxRps;
                            delayMs = Math.Max(delayMs, (int)Math.Ceiling(need * 1000));
                        }
                        else _tokens -= 1.0;
                    }
                    if (_minIntervalMs > 0 && _lastRequest != DateTime.MinValue)
                    {
                        var since = (now - _lastRequest).TotalMilliseconds;
                        if (since < _minIntervalMs)
                            delayMs = Math.Max(delayMs, (int)Math.Ceiling(_minIntervalMs - since));
                    }
                    _lastRequest = now.AddMilliseconds(delayMs);
                }
                if (delayMs > 0)
                {
                    try { await Task.Delay(delayMs, token); }
                    catch (OperationCanceledException) { throw; }
                }
            }
        }
    }
}
