using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CadTranslatePlugin.Config;
using CadTranslatePlugin.Extractor;

namespace CadTranslatePlugin.Translation
{
    /// <summary>
    /// D2：本地翻译缓存。
    /// 以“原文 + 模型 + 源语言 + 目标语言”为键，缓存成功译文到磁盘，
    /// 相同内容再次出现时直接命中，避免重复调用 DeepSeek、省 token 提速。
    /// 存储：%APPDATA%\CadTranslatePlugin\translation_cache.tsv（行：key\t译文）
    /// key = SHA256(原文|模型|源|目标) 的十六进制前 16 位，避免超长与特殊字符问题。
    /// 并发安全（ConcurrentDictionary），磁盘读写带容错。
    /// </summary>
    public sealed class TranslationCache : IDisposable
    {
        private const string FileName = "translation_cache.tsv";
        private const int MaxEntries = 20000; // 防止无限膨胀

        private readonly ConcurrentDictionary<string, string> _map;
        private readonly string _filePath;
        private readonly bool _enabled;
        private readonly object _saveLock = new object();

        public TranslationCache(AppConfig config)
        {
            _enabled = config?.UseTranslationCache ?? false;
            _map = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
            if (!_enabled) return;

            _filePath = Path.Combine(AppConfig.ConfigDirectory, FileName);
            Load();
        }

        /// <summary>查询缓存：命中返回译文，未命中返回 null。</summary>
        public string Get(string original, AppConfig config)
        {
            if (!_enabled || string.IsNullOrWhiteSpace(original)) return null;
            var key = MakeKey(original, config);
            return _map.TryGetValue(key, out var v) ? v : null;
        }

        /// <summary>写入缓存（仅当开启且译文非空）。</summary>
        public void Put(string original, string translated, AppConfig config)
        {
            if (!_enabled || string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(translated)) return;
            if (_map.Count >= MaxEntries) return; // 已满，跳过（不淘汰策略，简单起见）
            var key = MakeKey(original, config);
            _map[key] = translated;
        }

        /// <summary>保存到磁盘（一般由 Dispose 或任务结束调用）。</summary>
        public void Flush()
        {
            if (!_enabled || _map.IsEmpty) return;
            lock (_saveLock)
            {
                try
                {
                    Directory.CreateDirectory(AppConfig.ConfigDirectory);
                    var sb = new StringBuilder();
                    foreach (var kv in _map)
                    {
                        sb.Append(kv.Key).Append('\t')
                          .Append(kv.Value.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ")).Append('\n');
                    }
                    File.WriteAllText(_filePath, sb.ToString(), new UTF8Encoding(false));
                }
                catch (Exception)
                {
                    // 缓存写失败不影响翻译主流程
                }
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                foreach (var line in File.ReadAllLines(_filePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var idx = line.IndexOf('\t');
                    if (idx <= 0) continue;
                    var key = line.Substring(0, idx);
                    var val = line.Substring(idx + 1);
                    if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(val))
                        _map[key] = val;
                }
            }
            catch (Exception)
            {
                // 缓存损坏则忽略，不阻断
            }
        }

        private static string MakeKey(string original, AppConfig config)
        {
            // 缓存键规范化：剥离 MTEXT 格式码并折叠空白，使“干燥系统”与“\f…;干燥系统”命中同一缓存，提升命中率
            var norm = NormalizeForCache(original);
            var src = string.Join("|", new[]
            {
                norm, config?.Model ?? "", config?.SourceLanguage ?? "", config?.TargetLanguage ?? ""
            });
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(src));
                var hex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                return hex.Substring(0, 16);
            }
        }

        /// <summary>把原文规范化为缓存键用的纯净文本（仅用于建键，不影响译文内容）。</summary>
        private static string NormalizeForCache(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? string.Empty;
            var plain = EntityExtractor.StripMTextFormat(s);
            var sb = new StringBuilder(plain.Length);
            var prevSpace = false;
            foreach (var c in plain)
            {
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace) sb.Append(' ');
                    prevSpace = true;
                }
                else { sb.Append(c); prevSpace = false; }
            }
            return sb.ToString().Trim();
        }

        public void Dispose() => Flush();
    }
}
