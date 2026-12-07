using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CadTranslatePlugin.Config;

namespace CadTranslatePlugin.Translation
{
    /// <summary>
    /// DeepSeek API 客户端。调用 OpenAI 兼容的 /chat/completions 接口，
    /// 要求模型以 JSON 返回“原文→译文”映射，便于程序可靠解析。
    /// 参考：https://api.deepseek.com/chat/completions
    /// 支持 CancellationToken 取消；取消时抛出 OperationCanceledException。
    /// </summary>
    public sealed class DeepSeekClient : ITranslationEngine
    {
        private readonly HttpClient _http;
        private readonly AppConfig _config;
        private readonly Terminology _terminology;
        private readonly RateLimiter _limiter;
        /// <summary>
        /// 全局并发闸门（v1.16）：改为实例级共享，使“上下文分组并行提交”时
        /// 仍在整体范围内受 MaxConcurrency 约束，不会因分组数多而把并发打到 N 倍。
        /// </summary>
        private readonly SemaphoreSlim _sem;

        public DeepSeekClient(AppConfig config, Terminology terminology)
        {
            _config = config ?? new AppConfig();
            _terminology = terminology;
            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(_config.TimeoutSeconds);
            _limiter = new RateLimiter(_config.MaxRequestsPerSecond, _config.MinRequestIntervalMs);
            _sem = new SemaphoreSlim(Math.Max(1, _config.MaxConcurrency));
        }

        /// <summary>
        /// 批量翻译一组文本。返回 原文(原样) → 译文 的映射。
        /// 底层会自动按 BatchSize 分批、并发（受 MaxConcurrency 限制）、失败重试；
        /// 支持 CancellationToken 取消（取消时抛出 OperationCanceledException）。
        /// </summary>
        /// <param name="texts">待翻译文本</param>
        /// <param name="progress">进度回调</param>
        /// <param name="token">取消令牌</param>
        /// <param name="contextGroup">A1 上下文分组名（如“图框-标题栏”）。非空时在请求中注入该上下文说明，提升术语一致性。</param>
        public async Task<Dictionary<string, string>> TranslateAsync(
            IList<string> texts, IProgress<string> progress, CancellationToken token, string contextGroup = null)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (texts == null || texts.Count == 0) return result;

            // 去重：相同原文只请求一次
            var unique = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in texts)
            {
                token.ThrowIfCancellationRequested();
                var key = t.Trim();
                if (string.IsNullOrEmpty(key)) continue;
                if (seen.Add(key)) unique.Add(key);
            }

            // 分批
            var batches = new List<List<string>>();
            for (var i = 0; i < unique.Count; i += _config.BatchSize)
            {
                batches.Add(unique.GetRange(i, Math.Min(_config.BatchSize, unique.Count - i)));
            }

            {
                var tasks = new List<Task>();
                for (var b = 0; b < batches.Count; b++)
                {
                    var batch = batches[b];
                    tasks.Add(Task.Run(async () =>
                    {
                        token.ThrowIfCancellationRequested();
                        await _sem.WaitAsync(token);
                        try
                        {
                            var map = await TranslateBatchWithRetryAsync(batch, token, contextGroup);
                            lock (result)
                            {
                                foreach (var kv in map) result[kv.Key] = kv.Value;
                            }
                        }
                        finally
                        {
                            _sem.Release();
                            progress?.Report($"批次 {b + 1}/{batches.Count} 完成");
                        }
                    }, token));
                }
                await Task.WhenAll(tasks);
            }
            return result;
        }

        /// <summary>
        /// 批量翻译：优先整批一次调用；若失败（JSON 解析失败/网络错误/429 等），
        /// 自动降级为逐条翻译，单条失败只置空、不影响其它条目，
        /// 避免“一条出错整批全失败”。失败条由上层标记，可经“补翻失败项”重试。
        /// </summary>
        private async Task<Dictionary<string, string>> TranslateBatchWithRetryAsync(List<string> batch, CancellationToken token, string contextGroup)
        {
            try
            {
                return await CallChatCompletionsAsync(batch, token, contextGroup);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // 整批失败 → 先重试一次，仍失败则二分拆分，最后才落到单条
            }

            try
            {
                return await CallChatCompletionsAsync(batch, token, contextGroup);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // 进入二分拆分
            }

            // v1.16：二分降级（原来直接逐条，30 条失败会瞬间放大成 30 次请求）
            if (batch.Count <= 1)
            {
                var single = batch.Count == 1 ? batch[0] : string.Empty;
                var one = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!string.IsNullOrEmpty(single)) one[single] = string.Empty; // 单条失败置空，由上层标记
                return one;
            }

            var mid = batch.Count / 2;
            var left = batch.GetRange(0, mid);
            var right = batch.GetRange(mid, batch.Count - mid);

            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            var leftMap = await TranslateBatchWithRetryAsync(left, token, contextGroup);
            foreach (var kv in leftMap) merged[kv.Key] = kv.Value;
            var rightMap = await TranslateBatchWithRetryAsync(right, token, contextGroup);
            foreach (var kv in rightMap) merged[kv.Key] = kv.Value;
            return merged;
        }

        /// <summary>单次 /chat/completions 调用，解析 JSON 返回映射。</summary>
        private async Task<Dictionary<string, string>> CallChatCompletionsAsync(List<string> batch, CancellationToken token, string contextGroup)
        {
            // C1：限流门控——每次实际 HTTP 请求前等待速率许可，避免突发请求触发 429
            await _limiter.WaitAsync(token);

            var systemPrompt = BuildSystemPrompt(batch);
            var userPayload = BuildUserPayload(batch, contextGroup);

            var body = new System.Text.StringBuilder();
            body.Append('{')
                .Append("\"model\":").Append(JsonEscape(_config.Model)).Append(',')
                .Append("\"temperature\":").Append(_config.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',');
            if (_config.UseThinking)
            {
                body.Append("\"thinking\":{\"type\":\"enabled\",\"effort\":\"high\"},");
            }
            body.Append("\"response_format\":{\"type\":\"json_object\"},")
                .Append("\"messages\":[")
                .Append("{\"role\":\"system\",\"content\":").Append(JsonEscape(systemPrompt)).Append("},")
                .Append("{\"role\":\"user\",\"content\":").Append(JsonEscape(userPayload)).Append("}")
                .Append("]}");

            var url = _config.BaseUrl.TrimEnd('/') + "/chat/completions";
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _config.ApiKey);
            request.Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json");

            using (var resp = await _http.SendAsync(request, token))
            {
                var json = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        $"HTTP {(int)resp.StatusCode} {resp.StatusCode}: {Truncate(json, 300)}");
                }
                return ParseMapping(json, batch);
            }
        }

        /// <summary>构造系统提示词（翻译规则 + 本批命中的术语表）。</summary>
        private string BuildSystemPrompt(List<string> batch)
        {
            var sb = new StringBuilder();
            sb.AppendLine("你是一名专业的 CAD 工程图纸翻译专家。");
            sb.Append("请把文本从").Append(_config.SourceLanguage)
              .Append("翻译为").Append(_config.TargetLanguage).AppendLine("。");
            sb.AppendLine("规则：");
            sb.AppendLine("1. 保留所有数字、符号、单位、尺寸值、百分号等不变；");
            sb.AppendLine("2. 保留 MTEXT 的格式控制码（如 \\f 字体、{\\C 颜色、\\P 换行）原样；");
            sb.AppendLine("3. 专业术语必须使用行业标准译法，保持全图一致；");
            sb.AppendLine("4. 图号、编号、材料牌号、规格代号等专有编号保持原样不译；");
            if (_config.CompactTranslation)
            {
                sb.AppendLine("5. 译文必须简短适配图纸空间：省略冠词与 be 动词，用名词短语代替完整句；");
                sb.AppendLine("   优先用行业缩写（如 Assy、Qty、Dia、Mat、Ref、Typ），短标注/图框字段/标题栏更要从简；");
                sb.AppendLine("   目标是与原文显示宽度接近，不要比原文长出一倍；");
                sb.AppendLine("6. 输出必须为合法 JSON 对象，键为原文，值为译文，不允许额外字段。");
            }
            else
            {
                sb.AppendLine("5. 输出必须为合法 JSON 对象，键为原文，值为译文，不允许额外字段。");
            }
            var frag = _terminology?.BuildPromptFragmentFor(_config.TargetLanguage, batch);
            if (!string.IsNullOrWhiteSpace(frag))
            {
                sb.AppendLine();
                sb.Append(frag);
            }
            return sb.ToString();
        }

        /// <summary>构造用户请求体：把批量文本以 JSON 数组形式传给模型，可附带上下文说明。</summary>
        private static string BuildUserPayload(List<string> batch, string contextGroup)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(contextGroup))
            {
                sb.Append("以下文本来自图纸的“").Append(contextGroup)
                  .Append("”上下文（例如标题栏/图框/同一图层），请结合该用途保持术语一致。");
            }
            sb.Append("请翻译以下 JSON 数组中的每个字符串，输出 JSON 对象 {原文:译文}。数组：");
            sb.Append('[');
            for (var i = 0; i < batch.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(JsonEscape(batch[i]));
            }
            sb.Append(']');
            return sb.ToString();
        }

        /// <summary>解析响应 JSON，容错地提取 原文→译文 映射。</summary>
        private Dictionary<string, string> ParseMapping(string json, List<string> batch)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var content = ExtractContent(json);
                if (string.IsNullOrWhiteSpace(content)) return map;

                var parsed = SimpleJsonObject.Parse(content);
                if (parsed != null)
                {
                    foreach (var kv in parsed)
                    {
                        map[kv.Key] = kv.Value ?? string.Empty;
                    }
                }
            }
            catch (Exception)
            {
                // JSON 解析失败：退化到逐条空映射，交由上层报告
            }

            // 兜底：保证每个原文至少有一个键（值为空则上层标记失败）
            foreach (var t in batch)
            {
                if (!map.ContainsKey(t)) map[t] = string.Empty;
            }
            return map;
        }

        /// <summary>从 ChatCompletions 响应中抽取 choices[0].message.content。</summary>
        private static string ExtractContent(string json)
        {
            // 用轻量方式定位 "content" 字段值（choices[0].message.content）
            var doc = SimpleJsonObject.Parse(json);
            if (doc == null) return string.Empty;
            if (doc.TryGetValue("choices", out var choicesArr) && choicesArr != null &&
                choicesArr.StartsWith("[", StringComparison.Ordinal))
            {
                // 解析数组第一项
                var first = SimpleJsonArray.First(choicesArr);
                if (first != null)
                {
                    var msgObj = SimpleJsonObject.Parse(first);
                    if (msgObj != null && msgObj.TryGetValue("message", out var msgStr))
                    {
                        var msg = SimpleJsonObject.Parse(msgStr);
                        if (msg != null && msg.TryGetValue("content", out var content))
                        {
                            return content;
                        }
                    }
                }
            }
            return string.Empty;
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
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

        /// <summary>
        /// 自包含的轻量 JSON 对象解析器（仅支持扁平 string→string 对象，
        /// 足够解析翻译响应 {原文:译文}）。避免依赖 System.Text.Json / Newtonsoft。
        /// </summary>
        private sealed class SimpleJsonObject : Dictionary<string, string>
        {
            /// <summary>解析顶层 JSON 对象。失败返回 null。</summary>
            public static SimpleJsonObject Parse(string json)
            {
                if (string.IsNullOrWhiteSpace(json)) return null;
                json = json.Trim();
                if (!json.StartsWith("{")) return null;

                var obj = new SimpleJsonObject();
                var i = 1; // 跳过 '{'
                var len = json.Length;
                while (i < len)
                {
                    // 跳过空白与逗号
                    while (i < len && (char.IsWhiteSpace(json[i]) || json[i] == ',' || json[i] == ';'))
                        i++;
                    if (i >= len) break;
                    if (json[i] == '}') break;

                    var key = ReadString(json, ref i);
                    if (key == null) break;

                    while (i < len && (char.IsWhiteSpace(json[i]) || json[i] == ':'))
                        i++;

                    // 读取值：字符串或基础值/对象/数组（按需简化）
                    var value = ReadValue(json, ref i);
                    obj[key] = value ?? string.Empty;

                    // 继续
                }
                return obj;
            }

            private static string ReadString(string s, ref int i)
            {
                if (i >= s.Length || s[i] != '"') return null;
                i++; // 跳过开头引号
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
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'u':
                                if (i + 5 < s.Length)
                                {
                                    var hex = s.Substring(i + 2, 4);
                                    if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                                        System.Globalization.CultureInfo.InvariantCulture, out var code))
                                        sb.Append((char)code);
                                    i += 4;
                                }
                                break;
                            default: sb.Append(n); break;
                        }
                        i += 2;
                        continue;
                    }
                    sb.Append(c);
                    i++;
                }
                return null; // 未闭合
            }

            private static string ReadValue(string s, ref int i)
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i >= s.Length) return string.Empty;
                var c = s[i];
                if (c == '"') return ReadString(s, ref i) ?? string.Empty;

                // 数值 / true / false / null / 对象 / 数组：用字符串感知扫描取值边界
                var start = i;
                DeepSeekJsonHelper.ScanValue(s, ref i);
                return s.Substring(start, i - start).Trim();
            }
        }

        /// <summary>轻量 JSON 数组辅助：取数组第一个元素（含字符串/对象）。</summary>
        private static class SimpleJsonArray
        {
            public static string First(string json)
            {
                if (string.IsNullOrWhiteSpace(json)) return null;
                json = json.Trim();
                if (!json.StartsWith("[")) return null;
                var i = 1;
                while (i < json.Length && (char.IsWhiteSpace(json[i]) || json[i] == ','))
                    i++;
                if (i >= json.Length || json[i] == ']') return null;

                // 用字符串感知扫描取第一个元素（对象/字符串/标量均可）
                var start = i;
                DeepSeekJsonHelper.ScanValue(json, ref i);
                return json.Substring(start, i - start).Trim();
            }
        }

        private static class DeepSeekJsonHelper
        {
            /// <summary>返回从 start（指向 '"'）开始的字符串的结束索引（指向闭合引号后）。</summary>
            public static int SkipString(string s, int start)
            {
                var i = start + 1;
                while (i < s.Length)
                {
                    if (s[i] == '\\') { i += 2; continue; }
                    if (s[i] == '"') return i + 1;
                    i++;
                }
                return s.Length;
            }

            /// <summary>
            /// 字符串感知的值扫描：从当前位置（值起始）前进到该值结束（含）。
            /// 扫描嵌套 { } / [ ] 时正确跳过字符串字面量，因此字符串内部出现的
            /// { } [ ] , 不会干扰结构判断（如 thinking 模式的 reasoning_content）。
            /// </summary>
            public static void ScanValue(string s, ref int i)
            {
                if (i >= s.Length) return;
                var c = s[i];
                if (c == '"')
                {
                    i = SkipString(s, i);
                    return;
                }
                if (c == '{' || c == '[')
                {
                    var depth = 0;
                    while (i < s.Length)
                    {
                        var ch = s[i];
                        if (ch == '"') { i = SkipString(s, i); continue; }
                        if (ch == '{' || ch == '[') depth++;
                        else if (ch == '}' || ch == ']')
                        {
                            depth--;
                            if (depth == 0) { i++; break; }
                        }
                        i++;
                    }
                    return;
                }
                // 标量：直到结构分隔符（只在字符串外才有意义）
                while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']') i++;
            }
        }

        /// <summary>
        /// C1：简单令牌桶 + 最小间隔 的请求限流器。
        /// 用锁串行化许可发放，保证并发请求也不会超过设定速率，避免 DeepSeek 429 限流。
        /// maxRps&lt;=0 时不做速率限制；minIntervalMs&lt;=0 时不强制最小间隔。
        /// </summary>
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

            /// <summary>等待直到获得请求许可（可被取消）。</summary>
            public async Task WaitAsync(CancellationToken token)
            {
                if (_maxRps <= 0 && _minIntervalMs <= 0) return;

                var delayMs = 0;
                lock (_lock)
                {
                    var now = DateTime.UtcNow;
                    if (_maxRps > 0)
                    {
                        // 令牌桶：按已过时间补充令牌，上限为桶容量（1 秒的令牌数）
                        var elapsed = (now - _lastRefill).TotalSeconds;
                        _lastRefill = now;
                        _tokens = Math.Min(_maxRps, _tokens + elapsed * _maxRps);

                        if (_tokens < 1.0)
                        {
                            // 无令牌：等待补齐 1 个令牌所需时间
                            var need = (1.0 - _tokens) / _maxRps;
                            delayMs = Math.Max(delayMs, (int)Math.Ceiling(need * 1000));
                        }
                        else
                        {
                            _tokens -= 1.0;
                        }
                    }

                    // 最小间隔约束
                    if (_minIntervalMs > 0 && _lastRequest != DateTime.MinValue)
                    {
                        var sinceLast = (now - _lastRequest).TotalMilliseconds;
                        if (sinceLast < _minIntervalMs)
                            delayMs = Math.Max(delayMs, (int)Math.Ceiling(_minIntervalMs - sinceLast));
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
