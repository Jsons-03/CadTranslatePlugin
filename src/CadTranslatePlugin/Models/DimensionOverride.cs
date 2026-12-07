using System;
using System.Collections.Generic;
using System.Text;

namespace CadTranslatePlugin.Models
{
    /// <summary>
    /// 尺寸标注“附加文字”的结构化解析（尺寸标注细节保护）：
    /// 把 Dimension.DimensionText（可能含 &lt;&gt; 数值占位、公差、单位、倍数、直径符号等）
    /// 拆成：
    ///   - 受保护片段：数值/公差/单位/符号/&lt;&gt; —— 翻译时原样保留，绝不外送
    ///   - 可翻译片段：真正的说明文字（如“钻孔”“攻丝”）—— 只把这些送去翻译
    /// 模板用 {T0},{T1}… 标记可翻译片段的位置，回写时逐段替换，
    /// 从而保证数值、公差、单位、占位符结构在翻译后不被破坏。
    /// </summary>
    public sealed class DimensionOverride
    {
        /// <summary>完整覆盖串模板，含 {Tk} 标记与受保护片段。</summary>
        public string Template { get; private set; } = string.Empty;

        /// <summary>各可翻译片段的原文（与模板中 {Tk} 一一对应）。</summary>
        public List<string> OriginalTexts { get; } = new List<string>();

        /// <summary>是否存在需要翻译的说明文字。</summary>
        public bool HasTranslatable => OriginalTexts.Count > 0;

        public static DimensionOverride Parse(string dimText)
        {
            var ov = new DimensionOverride();
            if (string.IsNullOrEmpty(dimText))
            {
                ov.Template = string.Empty;
                return ov;
            }

            var sb = new StringBuilder();
            int i = 0, len = dimText.Length;
            while (i < len)
            {
                if (dimText[i] == '<' && i + 1 < len && dimText[i + 1] == '>')
                {
                    sb.Append("<>");
                    i += 2;
                    continue;
                }

                if (IsProtectedChar(dimText[i]))
                {
                    // 受保护片段：数字/公差/单位/符号；数字后紧跟字母视为单位并入（如 50mm、Φ50H7、2x）
                    int s = i;
                    bool sawDigit = char.IsDigit(dimText[i]);
                    i++;
                    while (i < len)
                    {
                        char d = dimText[i];
                        if (d == '<' && i + 1 < len && dimText[i + 1] == '>') break;
                        if (IsProtectedChar(d))
                        {
                            if (char.IsDigit(d)) sawDigit = true;
                            i++;
                            continue;
                        }
                        if (sawDigit && char.IsLetter(d)) { i++; continue; }
                        break;
                    }
                    sb.Append(dimText.Substring(s, i - s));
                    continue;
                }

                // 可翻译片段（含前导/尾随空白，保证回写间距不变）
                int t = i;
                while (i < len && char.IsWhiteSpace(dimText[i])) i++;
                int coreStart = i;
                while (i < len && !IsProtectedChar(dimText[i])
                       && !(dimText[i] == '<' && i + 1 < len && dimText[i + 1] == '>')) i++;
                int coreEnd = i;
                int trailStart = i;
                while (i < len && char.IsWhiteSpace(dimText[i])) i++;

                if (coreStart < coreEnd)
                {
                    sb.Append(dimText.Substring(t, coreStart - t));
                    sb.Append("{T").Append(ov.OriginalTexts.Count).Append("}");
                    ov.OriginalTexts.Add(dimText.Substring(coreStart, coreEnd - coreStart));
                    sb.Append(dimText.Substring(trailStart, i - trailStart));
                }
                else
                {
                    sb.Append(dimText.Substring(t, i - t)); // 纯空白原样保留
                }
            }

            ov.Template = sb.ToString();
            return ov;
        }

        /// <summary>用各可翻译片段的译文重建完整覆盖串；译文缺失时保留对应原文。</summary>
        public string Reassemble(IList<string> translations)
        {
            var sb = new StringBuilder(Template);
            for (int k = 0; k < OriginalTexts.Count; k++)
            {
                var val = (translations != null && k < translations.Count && !string.IsNullOrWhiteSpace(translations[k]))
                    ? translations[k].Trim()
                    : OriginalTexts[k];
                sb.Replace("{T" + k + "}", val);
            }
            return sb.ToString();
        }

        private static bool IsProtectedChar(char c)
        {
            if (char.IsDigit(c)) return true;
            switch (c)
            {
                case '.':
                case '+':
                case '-':
                case '±':
                case '%':
                case '°':
                case 'ø':
                case 'Φ':
                case '/':
                case '*':
                case '×':
                case ':':
                    return true;
                default:
                    return false;
            }
        }
    }
}
