using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace CadTranslatePlugin.Writer
{
    /// <summary>
    /// A3：单位 / 材料牌号 / 规格代号二次校验器。
    /// 目标：翻译回写前，确保译文没有丢失原文中的“受保护 token”——
    ///  数字（含小数、正负、百分号）、单位（mm/m/kg/DN/Φ/φ/° 等）、材料牌号（Q235/C10/H型钢 等）、
    ///  规格代号（如 M16、DN50、Φ20、H400x200 等）。若模型把这些 token 改动或丢失，自动从原文回填到译文。
    /// 纯文本处理，不依赖 AutoCAD 对象。
    /// </summary>
    public static class TokenGuard
    {
        // 常见材料牌号 / 规格前缀（供正则与词级校验用）
        private static readonly HashSet<string> UnitTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mm","cm","m","km","in","ft","kg","g","t","ton","kN","MPa","Pa","MPa","KPa","L","ml","m3",
            "mm2","m2","°","°C","℃","%","DN","Φ","φ","P","PC","PCS","x","×"
        };

        // 材料牌号（含数字+字母组合，如 Q235、C10、C20、C30、S235、Q355）
        private static readonly Regex MaterialRegex =
            new Regex(@"(?i)\b(?:Q|C|S|H|HRB|HPB|M|L|T|F|W|G|Z|Y|U|I)[0-9]{1,3}(?:[A-Z]|[0-9])?\b",
                RegexOptions.Compiled);

        // 规格代号：字母数字混合（如 DN50、Φ20、M16、H400x200、L100x10、U200）
        private static readonly Regex SpecRegex =
            new Regex(@"(?i)(?:DN|Φ|φ|M|H|L|U|I|T|C|W|PL|RB|RB-|MS)[ ]?[0-9][0-9xX×.\-\s]{0,12}",
                RegexOptions.Compiled);

        // 纯数字（含小数、正负、百分号、尺寸对）
        private static readonly Regex NumberRegex =
            new Regex(@"(?<![A-Za-z])([+-]?\d+(?:\.\d+)?(?:e[+-]?\d+)?)(?![A-Za-z])",
                RegexOptions.Compiled);

        /// <summary>从原文提取所有“受保护 token”。</summary>
        public static List<string> ExtractProtectedTokens(string text)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return tokens;

            foreach (Match m in MaterialRegex.Matches(text)) tokens.Add(m.Value);
            foreach (Match m in SpecRegex.Matches(text)) tokens.Add(m.Value);
            foreach (Match m in NumberRegex.Matches(text)) tokens.Add(m.Value);
            return tokens;
        }

        /// <summary>
        /// 校验并修复译文：确保原文的每个受保护 token 都出现在译文中。
        /// 对丢失的 token，按“数值型插入数值、牌号型插入牌号”策略回填到译文开头（带空格）。
        /// 返回修复后的译文。若开启校验但无法确定策略，则原样返回译文（不强行改动）。
        /// </summary>
        public static string GuardAndRestore(string original, string translated)
        {
            if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(translated))
                return translated;

            var protectedTokens = ExtractProtectedTokens(original);
            if (protectedTokens.Count == 0) return translated;

            var sb = new StringBuilder(translated);
            var missing = new List<string>();

            foreach (var tok in protectedTokens)
            {
                if (sb.ToString().IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (!missing.Contains(tok)) missing.Add(tok);
            }

            if (missing.Count == 0) return translated;

            // 数字/牌号统一前置回填（工程图纸惯例：规格/牌号一般前置），以空格分隔
            foreach (var tok in missing)
            {
                if (sb.Length > 0) sb.Insert(0, " ");
                sb.Insert(0, tok);
            }
            return sb.ToString();
        }
    }
}
