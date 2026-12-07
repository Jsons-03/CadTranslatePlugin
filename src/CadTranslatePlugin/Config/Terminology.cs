using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace CadTranslatePlugin.Config
{
    /// <summary>
    /// 多级专业术语库（方案C）。
    /// 架构：
    ///  - 内置基础库 common（通用机械制造）+ 行业库 rotary-kiln（烘干设备/回转窑），
    ///    以嵌入资源形式随 DLL 提供，始终可用、可启停；
    ///  - 用户自定义库 terminology.tsv（%APPDATA%），最高优先级、始终启用；
    ///  - 提示词注入（BuildPromptFragment）与后置强制替换（ForceReplace）只使用
    ///    "启用的内置库 + 用户库" 的合并结果，用户库词条覆盖内置库同名词条。
    /// 存储格式：每行 “原文<TAB>译文”，支持 # 注释。
    /// </summary>
    public sealed class Terminology
    {
        private const string UserFileName = "terminology.tsv";

        /// <summary>一套术语库（内置或用户）。</summary>
        public sealed class TermSet
        {
            public string Key { get; }
            public string DisplayName { get; }
            public bool Builtin { get; }
            public bool Enabled { get; set; } = true;

            private readonly Dictionary<string, string> _entries =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public TermSet(string key, string displayName, bool builtin)
            {
                Key = key; DisplayName = displayName; Builtin = builtin;
            }

            public IReadOnlyDictionary<string, string> Entries => _entries;
            public int Count => _entries.Count;

            public void Add(string source, string target)
            {
                if (string.IsNullOrWhiteSpace(source)) return;
                _entries[source.Trim()] = target?.Trim() ?? string.Empty;
            }

            public void AddLine(string rawLine)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#")) return;
                var idx = line.IndexOf('\t');
                if (idx < 0) idx = line.IndexOf(',');
                if (idx <= 0) return;
                Add(line.Substring(0, idx).Trim(), line.Substring(idx + 1).Trim());
            }
        }

        private readonly List<TermSet> _sets = new List<TermSet>();
        private TermSet _userSet;

        /// <summary>内置中→西术语库（目标语言为西班牙语时启用），避免英文译文污染西语输出。</summary>
        private readonly TermSet _spanishSet = new TermSet("spanish", "通用机械·烘干回转窑（中→西）", true);

        /// <summary>内置中→巴葡术语库（目标语言为葡萄牙语（巴西）时启用）。</summary>
        private readonly TermSet _portugueseSet = new TermSet("portuguese", "通用机械·烘干回转窑（中→巴葡）", true);

        /// <summary>一套库的唯一标识（如 common / rotary-kiln / user）。</summary>
        public string FilePath => Path.Combine(AppConfig.ConfigDirectory, UserFileName);

        public Terminology()
        {
            AddBuiltin("common", "通用机械制造", "CadTranslatePlugin.Config.TermSets.common.tsv");
            AddBuiltin("rotary-kiln", "烘干设备·回转窑", "CadTranslatePlugin.Config.TermSets.rotary-kiln.tsv");

            // 内置中→西术语库：独立加载，不参与可启停的英文库，仅在目标语言为西语时使用
            LoadSpanishSet();
            LoadPortugueseSet();

            _userSet = new TermSet("user", "用户自定义", false);
            LoadUser();
            _sets.Add(_userSet);
        }

        private void LoadSpanishSet()
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(
                    "CadTranslatePlugin.Config.TermSets.spanish.tsv"))
                {
                    if (s != null)
                    {
                        using (var r = new StreamReader(s, Encoding.UTF8))
                        {
                            string line;
                            while ((line = r.ReadLine()) != null) _spanishSet.AddLine(line);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 西语库读取失败则保留空库，不影响运行
            }
        }

        private void LoadPortugueseSet()
        {
            LoadSpecialSet(_portugueseSet, "CadTranslatePlugin.Config.TermSets.portuguese.tsv");
        }

        private static void LoadSpecialSet(TermSet set, string resourceName)
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
                {
                    if (s != null)
                    {
                        using (var r = new StreamReader(s, Encoding.UTF8))
                        {
                            string line;
                            while ((line = r.ReadLine()) != null) set.AddLine(line);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 特殊语种库读取失败则保留空库，不影响运行
            }
        }

        /// <summary>是否目标语言为西班牙语（设置里存的是 "Español"）。</summary>
        public static bool IsSpanishTarget(string targetLanguage)
        {
            var t = (targetLanguage ?? string.Empty).Trim();
            return t.IndexOf("Español", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("Spanish", StringComparison.OrdinalIgnoreCase) >= 0
                || string.Equals(t, "es", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "spa", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>是否目标语言为葡萄牙语（含巴西葡语）。</summary>
        public static bool IsPortugueseTarget(string targetLanguage)
        {
            var t = (targetLanguage ?? string.Empty).Trim();
            return t.IndexOf("Português", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("Portuguese", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("Brasil", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("Brazil", StringComparison.OrdinalIgnoreCase) >= 0
                || string.Equals(t, "pt", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "por", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>目标语言为中文时不做字体映射（中文需要中文字体）。</summary>
        public static bool IsChineseTarget(string targetLanguage)
        {
            var t = (targetLanguage ?? string.Empty).Trim();
            return t.StartsWith("中文") || t.StartsWith("Chinese", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "zh", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>目标语言对应的“专用术语库”（西语/巴葡）；其他语言返回 null，改用英文库+用户库。</summary>
        private TermSet TargetSpecialSet(string targetLanguage)
        {
            if (IsSpanishTarget(targetLanguage)) return _spanishSet;
            if (IsPortugueseTarget(targetLanguage)) return _portugueseSet;
            return null;
        }

        private static string SpecialHeader(TermSet set)
        {
            var langName = string.Equals(set.Key, "portuguese", StringComparison.OrdinalIgnoreCase)
                ? "巴西葡萄牙语"
                : "西班牙语";
            return "以下是本专业领域的固定术语对照（中文 => " + langName + "），翻译时必须严格遵守：";
        }

        /// <summary>全部术语库（内置在前，用户库最后）。</summary>
        public IReadOnlyList<TermSet> Sets => _sets;

        /// <summary>用户自定义库。</summary>
        public TermSet UserSet => _userSet;

        /// <summary>用户自定义库词条（兼容旧 UI 的文本编辑）。</summary>
        public IReadOnlyDictionary<string, string> Items => _userSet.Entries;

        public int Count => _userSet.Count;

        // ---------- 内置库 ----------
        private void AddBuiltin(string key, string displayName, string resourceName)
        {
            var set = new TermSet(key, displayName, true);
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
                {
                    if (s != null)
                    {
                        using (var r = new StreamReader(s, Encoding.UTF8))
                        {
                            string line;
                            while ((line = r.ReadLine()) != null) set.AddLine(line);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 内置库读取失败则保留空库，不影响运行
            }
            _sets.Add(set);
        }

        // ---------- 用户库 ----------
        private void LoadUser()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    _userSet.AddLine(line);
                }
            }
            catch (Exception)
            {
                // 术语表损坏不影响运行
            }
        }

        public void Load() => LoadUser();

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppConfig.ConfigDirectory);
                var sb = new StringBuilder();
                sb.AppendLine("# 用户自定义术语：原文<TAB>译文（每行一对，可加 # 注释）");
                foreach (var kv in _userSet.Entries)
                {
                    sb.Append(kv.Key).Append('\t').Append(kv.Value).AppendLine();
                }
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // 忽略写入失败
            }
        }

        public void Add(string source, string target) => _userSet.Add(source, target);

        public bool Contains(string source) => _userSet.Entries.ContainsKey(source.Trim());

        // ---------- 启停 ----------
        /// <summary>按配置的启停键列表应用各内置库开关（用户库始终启用）。</summary>
        public void ApplyEnabled(IEnumerable<string> enabledKeys)
        {
            if (enabledKeys == null) return;
            var keys = new HashSet<string>(enabledKeys, StringComparer.OrdinalIgnoreCase);
            foreach (var set in _sets)
            {
                if (!set.Builtin) continue;
                set.Enabled = keys.Contains(set.Key);
            }
        }

        public bool IsEnabled(string key)
        {
            var set = _sets.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
            return set != null && set.Enabled;
        }

        /// <summary>当前启用的库键（不含用户库）。</summary>
        public IEnumerable<string> EnabledKeys()
        {
            foreach (var set in _sets)
            {
                if (!set.Builtin) continue;
                if (set.Enabled) yield return set.Key;
            }
        }

        // ---------- 合并与注入 ----------
        /// <summary>合并“启用的内置库 + 用户库”的词条，用户库优先级更高。</summary>
        public IEnumerable<KeyValuePair<string, string>> ActiveEntries()
        {
            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var set in _sets)
            {
                if (!set.Enabled) continue;
                foreach (var kv in set.Entries) merged[kv.Key] = kv.Value;
            }
            return merged;
        }

        /// <summary>
        /// v1.16：按“本批文本实际命中的术语”裁剪提示词片段。
        /// 全量术语逐批重复注入会让每次请求的输入 token 暴涨（术语库越大越慢），
        /// 而一批 60 条文本真正涉及的术语通常只有几十条，按需裁剪可明显降低首字延迟与费用。
        /// </summary>
        public string BuildPromptFragmentFor(string targetLanguage, IEnumerable<string> texts)
        {
            if (texts == null) return BuildPromptFragment(targetLanguage);

            var list = new List<string>();
            foreach (var t in texts)
            {
                if (!string.IsNullOrEmpty(t)) list.Add(t);
            }
            if (list.Count == 0) return string.Empty;

            IEnumerable<KeyValuePair<string, string>> source;
            string header;
            var special = TargetSpecialSet(targetLanguage);
            if (special != null)
            {
                if (special.Count == 0) return string.Empty;
                source = special.Entries;
                header = SpecialHeader(special);
            }
            else
            {
                source = ActiveEntries();
                header = "以下是本专业领域的固定术语对照，翻译时必须严格遵守：";
            }

            var sb = new StringBuilder();
            var started = false;
            foreach (var kv in source)
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;
                if (!BatchContains(list, kv.Key)) continue;
                if (!started) { sb.AppendLine(header); started = true; }
                sb.Append('-').Append(' ').Append(kv.Key).Append(" => ").Append(kv.Value).AppendLine();
            }
            return sb.ToString();
        }

        /// <summary>判断本批文本是否提及该术语（大小写不敏感的子串匹配）。</summary>
        private static bool BatchContains(List<string> texts, string term)
        {
            foreach (var t in texts)
            {
                if (t.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>
        /// 构造提示词中用于术语约束的片段。
        /// 目标语言为西语时使用内置中→西术语库；否则使用“启用的内置英文库 + 用户库”。
        /// 避免把英文译文注入西语目标，诱导模型输出英文。
        /// </summary>
        public string BuildPromptFragment(string targetLanguage = null)
        {
            var special = TargetSpecialSet(targetLanguage);
            if (special != null)
            {
                if (special.Count == 0) return string.Empty;
                var sb = new StringBuilder();
                sb.AppendLine(SpecialHeader(special));
                foreach (var kv in special.Entries)
                {
                    sb.Append('-').Append(' ').Append(kv.Key).Append(" => ").Append(kv.Value).AppendLine();
                }
                return sb.ToString();
            }

            var entries = ActiveEntries().ToList();
            if (entries.Count == 0) return string.Empty;
            var sb2 = new StringBuilder();
            sb2.AppendLine("以下是本专业领域的固定术语对照，翻译时必须严格遵守：");
            foreach (var kv in entries)
            {
                sb2.Append('-').Append(' ').Append(kv.Key).Append(" => ").Append(kv.Value).AppendLine();
            }
            return sb2.ToString();
        }

        /// <summary>
        /// 后置强制替换：若原文包含某术语，而译文仍残留该中文术语（模型漏译），
        /// 用术语库的标准译文替换，保证专业术语 100% 命中。
        /// 最长词优先匹配；用户库词条优先。译文未含原文术语时不改动，避免误伤。
        /// 目标语言为西语时使用中→西术语库；否则用启用的英文库 + 用户库。
        /// </summary>
        public string ForceReplace(string original, string translation, string targetLanguage = null)
        {
            if (string.IsNullOrWhiteSpace(translation)) return translation;

            var special = TargetSpecialSet(targetLanguage);
            var terms = special != null
                ? SpecialMatches(special, original)
                : ActiveEntries()
                    .Where(kv => !string.IsNullOrWhiteSpace(kv.Key)
                                 && original != null
                                 && original.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(kv => kv.Key.Length)
                    .ToList();

            if (terms.Count == 0) return translation;

            var result = translation;
            foreach (var kv in terms)
            {
                if (result.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result = ReplaceIgnoreCase(result, kv.Key, kv.Value);
                }
            }
            return result;
        }

        /// <summary>专用术语库（西语/巴葡）中命中的词条（最长词优先）。</summary>
        private List<KeyValuePair<string, string>> SpecialMatches(TermSet set, string original)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (set == null || string.IsNullOrEmpty(original)) return list;
            foreach (var kv in set.Entries)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && original.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    list.Add(kv);
            }
            list.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
            return list;
        }

        private static string ReplaceIgnoreCase(string text, string find, string replace)
        {
            if (string.IsNullOrEmpty(find)) return text;
            var sb = new StringBuilder(text.Length);
            var idx = 0;
            var cmp = StringComparison.OrdinalIgnoreCase;
            while (true)
            {
                var at = text.IndexOf(find, idx, cmp);
                if (at < 0)
                {
                    sb.Append(text, idx, text.Length - idx);
                    break;
                }
                sb.Append(text, idx, at - idx);
                sb.Append(replace);
                idx = at + find.Length;
            }
            return sb.ToString();
        }
    }
}
