using System;
using System.Text.RegularExpressions;

namespace CadTranslatePlugin.Extractor
{
    /// <summary>
    /// 实体过滤规则：决定哪些文本需要翻译、哪些跳过（纯数字、纯符号、正则、图层/块过滤）。
    /// 该层不依赖 AutoCAD 数据库，可独立单元测试。
    /// </summary>
    public sealed class EntityFilter
    {
        private readonly Config.AppConfig _config;
        private readonly Regex[] _skipRegexes;
        private readonly System.Collections.Generic.HashSet<string> _layerWhite;
        private readonly System.Collections.Generic.HashSet<string> _layerBlack;
        private readonly System.Collections.Generic.HashSet<string> _blockWhite;

        public EntityFilter(Config.AppConfig config)
        {
            _config = config ?? new Config.AppConfig();
            _skipRegexes = CompileRegex(_config.SkipRegex);
            _layerWhite = ToSet(_config.LayerWhitelist);
            _layerBlack = ToSet(_config.LayerBlacklist);
            _blockWhite = ToSet(_config.BlockWhitelist);
        }

        private static System.Collections.Generic.HashSet<string> ToSet(string delimited)
        {
            var set = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(delimited)) return set;
            foreach (var part in delimited.Split(new[] { ';', '，', ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = part.Trim();
                if (t.Length > 0) set.Add(t);
            }
            return set;
        }

        private static Regex[] CompileRegex(string delimited)
        {
            if (string.IsNullOrWhiteSpace(delimited)) return new Regex[0];
            var list = new System.Collections.Generic.List<Regex>();
            foreach (var part in delimited.Split(new[] { ';', '，', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = part.Trim();
                if (t.Length == 0) continue;
                try { list.Add(new Regex(t, RegexOptions.Compiled)); }
                catch (ArgumentException) { /* 忽略无效正则 */ }
            }
            return list.ToArray();
        }

        /// <summary>图层是否应被处理（白名单优先，黑名单排除）。</summary>
        public bool LayerAllowed(string layer)
        {
            if (string.IsNullOrEmpty(layer)) return true;
            if (_layerBlack.Contains(layer)) return false;
            if (_layerWhite.Count > 0 && !_layerWhite.Contains(layer)) return false;
            return true;
        }

        /// <summary>块名是否应被处理（空白名单=全部）。</summary>
        public bool BlockAllowed(string blockName)
        {
            if (_blockWhite.Count == 0) return true;
            return _blockWhite.Contains(blockName);
        }

        /// <summary>按文本特征判断是否应跳过翻译。</summary>
        public bool ShouldSkipText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;

            var trimmed = text.Trim();

            // 纯数字（含小数点、正负号、百分比、尺寸单位符号）
            if (_config.SkipNumericOnly && IsNumericLike(trimmed)) return true;

            // 纯符号/纯标点
            if (_config.SkipSymbolOnly && IsSymbolOnly(trimmed)) return true;

            // 自定义正则
            foreach (var rx in _skipRegexes)
            {
                if (rx.IsMatch(trimmed)) return true;
            }

            return false;
        }

        /// <summary>是否“数字型”文本：数字、小数、百分号、正负号、单位（mm/mm²/°等）。</summary>
        private static bool IsNumericLike(string s)
        {
            var hasDigit = false;
            foreach (var c in s)
            {
                if (char.IsDigit(c)) { hasDigit = true; continue; }
                if (c == '.' || c == '-' || c == '+' || c == '/' || c == '%' ||
                    c == '×' || c == 'x' || c == '°' || c == 'ø' || c == 'φ' || c == '±' ||
                    c == ' ' || c == ',')
                {
                    continue;
                }
                // 单位 ASCII 字母（mm、cm、kg、N、MPa 等）允许；出现中文或普通英文单词则不算数字型
                if (char.IsLetter(c) && c < 128) continue;
                return false;
            }
            return hasDigit;
        }

        /// <summary>是否纯符号/标点/空白。</summary>
        private static bool IsSymbolOnly(string s)
        {
            foreach (var c in s)
            {
                if (!char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c))
                {
                    continue;
                }
                return false;
            }
            // 至少含一个非空白符号
            foreach (var c in s)
            {
                if (!char.IsWhiteSpace(c)) return true;
            }
            return false;
        }
    }
}
