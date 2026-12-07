using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CadTranslatePlugin.Config;
using CadTranslatePlugin.Extractor;
using CadTranslatePlugin.Models;

namespace CadTranslatePlugin.Translation
{
    /// <summary>
    /// 翻译编排器：把“提取 → 过滤 → DeepSeek 批量翻译 → 回写”拆成三个可独立执行的阶段，
    /// 便于 UI 把耗时的大模型网络请求放到后台线程，并在主线程保持可交互、可取消。
    /// 阶段说明：
    ///  1. Extract（主线程，快）：遍历图纸提取文本，不访问网络。
    ///  2. TranslateAsync（后台线程，慢）：调用 DeepSeek，支持 CancellationToken 取消。
    ///  3. WriteBack（主线程，快）：回写实体，支持 CancellationToken 取消。
    /// </summary>
    public sealed class TranslateOrchestrator
    {
        private readonly AppConfig _config;
        private readonly Terminology _terminology;
        private readonly EntityExtractor _extractor;
        private TranslationCache _cache;

        public TranslateOrchestrator(AppConfig config, Terminology terminology)
        {
            _config = config ?? new AppConfig();
            _terminology = terminology ?? new Terminology();
            _extractor = new EntityExtractor(_config);
            _cache = new TranslationCache(_config);
        }

        /// <summary>按配置创建翻译引擎（DeepSeek 大模型 / 百度翻译）。</summary>
        private ITranslationEngine CreateEngine()
        {
            if (string.Equals(_config.TranslationEngine, "Baidu", StringComparison.OrdinalIgnoreCase))
            {
                return new BaiduTranslateClient(_config);
            }
            return new DeepSeekClient(_config, _terminology);
        }

        /// <summary>最近一次全图提取的扫描范围摘要（空间数、块定义数、跳过的外部参照数）。</summary>
        public string LastScanSummary => _extractor.LastScanSummary;

        /// <summary>最近一次提取中，被“增量翻译”判定为已翻译而跳过的条数（v1.19）。</summary>
        public int LastIncrementalCount { get; private set; }

        /// <summary>
        /// 阶段一：提取图纸文本（主线程调用）。
        /// 提取完成后立即按伴随记录做增量判定（已译过的条目直接跳过）。
        /// </summary>
        /// <returns>提取到的待翻译项（含跳过标记）。</returns>
        public List<TranslateItem> Extract(bool useSelection, CancellationToken token, out bool cancelled)
        {
            cancelled = false;
            LastIncrementalCount = 0;
            if (token.IsCancellationRequested) { cancelled = true; return new List<TranslateItem>(); }

            var items = _extractor.Extract(useSelection, token, out cancelled);
            if (cancelled || items == null || items.Count == 0) return items ?? new List<TranslateItem>();

            try
            {
                LastIncrementalCount = Writer.IncrementalStore.ApplyToItems(items, _config);
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.WriteException("增量翻译匹配", ex);
            }
            return items;
        }

        /// <summary>
        /// 阶段二：调用 DeepSeek 批量翻译（后台线程调用，可取消）。
        /// 翻译成功后把译文写回 items 的 TranslatedText。
        /// </summary>
        /// <returns>翻译统计（成功/失败）。</returns>
        public TranslationResult TranslateAsync(
            IList<TranslateItem> toTranslate,
            CancellationToken token,
            IProgress<string> progress)
        {
            var result = new TranslationResult { TotalItems = toTranslate.Count };
            if (toTranslate.Count == 0) return result;

            // MTEXT 格式码保护：百度机器翻译不识别格式码（如 \fSimSun;、\H0.875x;），
            // 会把它们当普通文本翻译并在其中插空格，破坏格式码导致图纸上外露成乱码。
            // 因此百度引擎下翻译前剥离格式码（只发可见文字），译文回填时再套回前缀/后缀。
            var protectMText = string.Equals(_config.TranslationEngine, "Baidu", StringComparison.OrdinalIgnoreCase);
            var lookup = new Dictionary<TranslateItem, (string Key, string Prefix, string Suffix)>(toTranslate.Count);
            foreach (var it in toTranslate) lookup[it] = ProtectForTranslate(it, protectMText);

            // D2：先查本地缓存，命中直接取译文，未命中才进待调用列表
            var toCall = new List<TranslateItem>();
            var cacheHits = 0;
            foreach (var item in toTranslate)
            {
                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                if (item.FromIncremental) continue; // v1.19：增量已译条目，不再送翻译
                if (string.IsNullOrWhiteSpace(item.OriginalText))
                {
                    // 无可翻译文字（纯格式码/纯空白）：算跳过，不算失败，避免污染错误统计
                    item.Skipped = true;
                    continue;
                }
                var (key, _, _) = lookup[item];
                var cached = _cache?.Get(key, _config);
                if (!string.IsNullOrEmpty(cached))
                {
                    var body = _config.ForceTermReplace
                        ? (_terminology?.ForceReplace(key, cached, _config.TargetLanguage) ?? cached)
                        : cached;
                    item.TranslatedText = Assemble(lookup[item], body);
                    item.Succeeded = true;
                    item.FromCache = true;
                    result.Succeeded++;
                    cacheHits++;
                }
                else
                {
                    toCall.Add(item);
                }
            }
            result.FromCache = cacheHits;

            if (toCall.Count == 0)
            {
                progress?.Report($"全部命中本地缓存（{cacheHits} 条），无需调用 API。");
                return result;
            }

            progress?.Report($"共 {toTranslate.Count} 条：缓存命中 {cacheHits}，调用 API {toCall.Count} 条…");

            Dictionary<string, string> map;
            try
            {
                using (ITranslationEngine client = CreateEngine())
                {
                    // A1：按上下文分组翻译——把同上下文（图框/图层/尺寸/表格）的文本成组送模型，
                    // 组内仍由客户端去重+分批+限流，提升术语与语境一致性。
                    if (_config.UseContextGrouping)
                    {
                        map = new Dictionary<string, string>(StringComparer.Ordinal);
                        var groups = toCall
                            .GroupBy(i => string.IsNullOrWhiteSpace(i.ContextGroup) ? string.Empty : i.ContextGroup)
                            .ToList();

                        // v1.16：分组改为并发提交（原为串行 foreach + 同步等待，
                        // 图框/图层多时会有十几到几十组排队，是全图翻译最耗时的一环）。
                        // 外层闸门与引擎内部的批次闸门同为 MaxConcurrency，整体并发不会翻倍。
                        var done = 0;
                        Exception firstError = null;
                        var gate = new SemaphoreSlim(Math.Max(1, _config.MaxConcurrency));
                        var tasks = new List<Task>();

                        foreach (var g in groups)
                        {
                            var group = g;
                            tasks.Add(Task.Run(() =>
                            {
                                gate.Wait(token);
                                try
                                {
                                    token.ThrowIfCancellationRequested();
                                    var groupTexts = group.Select(i => lookup[i].Key).ToList();
                                    var gmap = client.TranslateAsync(groupTexts, progress, token, group.Key)
                                                       .GetAwaiter().GetResult();
                                    lock (map)
                                    {
                                        foreach (var kv in gmap) map[kv.Key] = kv.Value;
                                    }
                                    var d = Interlocked.Add(ref done, group.Count());
                                    progress?.Report($"上下文分组 {d}/{toCall.Count} 完成");
                                }
                                catch (Exception ex)
                                {
                                    if (firstError == null) firstError = ex;
                                }
                                finally
                                {
                                    gate.Release();
                                }
                            }, token));
                        }

                        try { Task.WaitAll(tasks.ToArray()); }
                        catch (AggregateException) { /* 各任务已自行捕获并记录 */ }
                        gate.Dispose();

                        if (firstError is OperationCanceledException) throw new OperationCanceledException(token);
                        if (firstError != null) throw firstError;
                    }
                    else
                    {
                        var texts = toCall.Select(i => lookup[i].Key).ToList();
                        map = client.TranslateAsync(texts, progress, token).GetAwaiter().GetResult();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw; // 由上层识别为取消
            }
            catch (Exception ex)
            {
                progress?.Report("翻译失败：" + ex.Message);
                throw new InvalidOperationException("翻译请求失败：" + ex.Message, ex);
            }

            // 回写映射 + 写入缓存（D2）
            foreach (var item in toCall)
            {
                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                var (key, _, _) = lookup[item];
                if (map.TryGetValue(key, out var translated) && !string.IsNullOrEmpty(translated))
                {
                    var body = _config.ForceTermReplace
                        ? (_terminology?.ForceReplace(key, translated, _config.TargetLanguage) ?? translated)
                        : translated;
                    item.TranslatedText = Assemble(lookup[item], body);
                    item.Succeeded = true;
                    result.Succeeded++;
                    _cache?.Put(key, body, _config);
                }
                else
                {
                    // 该条引擎未返回译文（已隔离，不影响其它条）。给出可操作的提示便于诊断。
                    item.ErrorMessage =
                        "翻译未返回译文（该条已单独隔离；若反复失败，请检查文本是否含特殊字符/超长，" +
                        "或翻译引擎配额/额度是否充足）。可用“补翻失败项”重试。";
                    result.Failed++;
                }
            }

            // v1.16：缓存及时落盘。原实现只在 Dispose 里 Flush，而 orchestrator 是局部对象、
            // 从未被 Dispose，等于缓存只活在内存里，进程退出即丢——同一张图纸重翻依旧全量请求。
            _cache?.Flush();
            return result;
        }

        /// <summary>把译文主体套回格式前缀/后缀。</summary>
        private static string Assemble((string Key, string Prefix, string Suffix) info, string body)
        {
            if (string.IsNullOrEmpty(info.Prefix) && string.IsNullOrEmpty(info.Suffix)) return body;
            return info.Prefix + body + info.Suffix;
        }

        /// <summary>
        /// 计算某条待翻译项的发送键与格式前缀/后缀。
        /// 百度引擎且为 MTEXT 时：剥离前导/尾随格式码，只发送可见文字（避免百度破坏格式码）；
        /// 其它情况（DeepSeek、或含复杂 {…} 组的多段 MTEXT）返回原样发送。
        /// </summary>
        private static (string Key, string Prefix, string Suffix) ProtectForTranslate(TranslateItem item, bool protectMText)
        {
            if (!protectMText || item.Kind != TranslateTargetKind.MText)
                return (item.OriginalText, string.Empty, string.Empty);

            var contents = item.OriginalText;
            if (string.IsNullOrEmpty(contents)) return (contents ?? string.Empty, string.Empty, string.Empty);

            var prefix = new System.Text.StringBuilder();
            var i = 0;
            var len = contents.Length;
            // 开头的 '{' 计入前缀
            if (i < len && contents[i] == '{') { prefix.Append('{'); i++; }
            // 收集前导控制码（\f…;、\H…; 等）
            while (i < len)
            {
                var c = contents[i];
                if (c == '\\' && i + 1 < len)
                {
                    var start = i;
                    i += 2;
                    while (i < len && contents[i] != ' ' && contents[i] != ';' && contents[i] != '{' && contents[i] != '}')
                        i++;
                    if (i < len && (contents[i] == ' ' || contents[i] == ';')) i++;
                    prefix.Append(contents, start, i - start);
                    continue;
                }
                break;
            }

            string suffix = string.Empty;
            string middle;
            if (len > 0 && contents[len - 1] == '}')
            {
                middle = contents.Substring(i, len - 1 - i);
                if (middle.IndexOf('{') >= 0 || middle.IndexOf('}') >= 0)
                    return (contents, string.Empty, string.Empty); // 中间含组标记，复杂，不保护
                suffix = "}";
            }
            else
            {
                middle = contents.Substring(i);
                if (middle.IndexOf('{') >= 0 || middle.IndexOf('}') >= 0)
                    return (contents, string.Empty, string.Empty); // 复杂，不保护
            }

            if (string.IsNullOrWhiteSpace(middle)) return (contents, string.Empty, string.Empty);
            return (middle, prefix.ToString(), suffix);
        }

        /// <summary>
        /// 阶段三：回写实体（主线程调用，可取消）。
        /// </summary>
        /// <param name="items">包含译文的结果项</param>
        /// <returns>回写失败数。</returns>
        public int WriteBack(IList<TranslateItem> items, CancellationToken token, IProgress<string> progress)
        {
            if (token.IsCancellationRequested) return 0;
            progress?.Report("正在写回实体…");
            var writer = new Writer.EntityWriter();
            return writer.WriteBack(items, _config, token, out _);
        }

        /// <summary>回滚上一次翻译（C3）。返回成功还原条数。</summary>
        public int RollbackLast(CancellationToken token)
        {
            return Writer.TranslationHistory.Instance.RollbackLast(token);
        }

        /// <summary>是否还有可回滚的翻译历史（C3）。</summary>
        public bool HasRollbackHistory => Writer.TranslationHistory.Instance.HasHistory;

        /// <summary>提取失败/未翻译的项目（D4 补翻用）。</summary>
        public static List<TranslateItem> GetFailedItems(IList<TranslateItem> items)
        {
            var failed = new List<TranslateItem>();
            if (items == null) return failed;
            foreach (var it in items)
            {
                if (!it.Succeeded && !string.IsNullOrWhiteSpace(it.OriginalText) && !it.Skipped)
                    failed.Add(it);
            }
            return failed;
        }

        /// <summary>提取阶段结果（供预览）。</summary>
        public List<TranslateItem> CurrentItems { get; set; }

        /// <summary>
        /// 人工修正回填：把用户手工修正的译文写入本地缓存（键按规范化原文），
        /// 后续遇到相同原文时直接复用该修正译文，无需再调 API。
        /// </summary>
        /// <param name="item">对应翻译项（提供原始文本）。</param>
        /// <param name="corrected">用户修正后的译文。</param>
        /// <returns>是否成功写入缓存。</returns>
        public bool LearnCorrection(TranslateItem item, string corrected)
        {
            if (item == null || string.IsNullOrWhiteSpace(corrected)) return false;
            if (string.IsNullOrWhiteSpace(item.OriginalText)) return false;
            _cache?.Put(item.OriginalText, corrected.Trim(), _config);
            _cache?.Flush();
            return true;
        }
    }
}
