using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadTranslatePlugin.Config;
using CadTranslatePlugin.Models;

namespace CadTranslatePlugin.Writer
{
    /// <summary>
    /// 增量翻译记录（v1.19）：
    /// 每张图纸旁存一个 `图纸名.dwg.translate.tsv`，按 **图元句柄(Handle)** 记录
    /// “当前显示文字 → 上次译文”。再次打开同一张图时：
    ///   - 句柄存在且实体当前文字与记录中的译文完全一致 → 判为“已翻译”，跳过请求；
    ///   - 否则按新条目正常翻译，并刷新记录。
    /// 句柄随图形保存，跨会话稳定；另存为/被他人编辑导致不一致时自动降级为“未翻译”。
    /// 文件格式：每行 handle \t 原文 \t 译文（\t 与换行做转义）。
    /// </summary>
    public static class IncrementalStore
    {
        private sealed class Entry
        {
            public string Source;
            public string Translation;
        }

        /// <summary>伴随文件路径；图纸未保存/名为空时返回 null。</summary>
        public static string GetStorePath(string dwgPath)
        {
            if (string.IsNullOrWhiteSpace(dwgPath)) return null;
            if (!dwgPath.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) return null;
            return dwgPath + ".translate.tsv";
        }

        /// <summary>
        /// 扫描阶段调用（主线程）：把“已翻译过”的条目标记为 Skipped + FromIncremental，
        /// 让它们既不进缓存、也不调用 API、更不回写。返回标记条数。
        /// </summary>
        public static int ApplyToItems(IList<TranslateItem> items, AppConfig config)
        {
            if (items == null || items.Count == 0) return 0;
            if (config == null || !config.UseIncremental || config.RetranslateExisting) return 0;
            if (config.TargetLanguage == null) return 0;

            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return 0;

            var path = GetStorePath(doc.Name);
            if (path == null || !File.Exists(path)) return 0;

            var map = Load(path);
            if (map.Count == 0) return 0;

            var marked = 0;
            var tr = doc.Database.TransactionManager.StartTransaction();
            try
            {
                foreach (var item in items)
                {
                    if (item == null || item.ObjectId.IsNull || !item.ObjectId.IsValid) continue;
                    if (string.IsNullOrWhiteSpace(item.OriginalText)) continue;

                    string handle;
                    try
                    {
                        var obj = tr.GetObject(item.ObjectId, OpenMode.ForRead, false);
                        if (obj == null) continue;
                        handle = obj.Handle.ToString();
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    Entry e;
                    if (!map.TryGetValue(handle, out e)) continue;
                    // 当前显示文字必须等于上次写入的译文，才认定“确实是本插件译过的同一条”
                    if (!string.Equals(e.Translation, item.OriginalText, StringComparison.Ordinal)) continue;

                    item.TranslatedText = e.Translation;
                    item.Succeeded = true;
                    item.Skipped = true;
                    item.FromIncremental = true;
                    marked++;
                }
                tr.Commit();
            }
            catch (Exception)
            {
                try { tr.Abort(); } catch (Exception) { }
            }
            finally
            {
                tr.Dispose();
            }
            return marked;
        }

        /// <summary>
        /// 回写成功后调用（需在回写事务内，便于直接取句柄）：把本次翻译结果合并进伴随文件。
        /// </summary>
        public static void Record(IList<TranslateItem> items, Transaction tr, AppConfig config)
        {
            if (items == null || items.Count == 0) return;
            if (config == null || !config.UseIncremental) return;

            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            var path = GetStorePath(doc.Name);
            if (path == null) return;

            var map = Load(path);
            var updated = 0;

            foreach (var item in items)
            {
                if (item == null || !item.Succeeded) continue;
                if (item.FromIncremental) continue;
                if (string.IsNullOrWhiteSpace(item.OriginalText) || string.IsNullOrWhiteSpace(item.TranslatedText)) continue;
                if (item.ObjectId.IsNull || !item.ObjectId.IsValid) continue;

                string handle;
                try
                {
                    var obj = tr.GetObject(item.ObjectId, OpenMode.ForRead, false);
                    if (obj == null) continue;
                    handle = obj.Handle.ToString();
                }
                catch (Exception)
                {
                    continue;
                }

                map[handle] = new Entry
                {
                    // 存“原文（中文）”便于人工核对；判定用的是译文
                    Source = item.OriginalText,
                    Translation = item.TranslatedText
                };
                updated++;
            }

            if (updated == 0) return;
            try { Save(path, map); }
            catch (Exception)
            {
                // 记录失败不影响图纸本身
            }
        }

        private static Dictionary<string, Entry> Load(string path)
        {
            var map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var r = new StreamReader(path, Encoding.UTF8))
                {
                    string line;
                    while ((line = r.ReadLine()) != null)
                    {
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        var parts = line.Split('\t');
                        if (parts.Length < 3) continue;
                        map[parts[0]] = new Entry
                        {
                            Source = Unescape(parts[1]),
                            Translation = Unescape(parts[2])
                        };
                    }
                }
            }
            catch (Exception)
            {
                return new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            }
            return map;
        }

        private static void Save(string path, Dictionary<string, Entry> map)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# CAD 一键翻译插件 增量翻译记录（按图元句柄）");
            sb.AppendLine("# handle\t原文\t译文");
            foreach (var kv in map)
            {
                sb.Append(kv.Key).Append('\t')
                  .Append(Escape(kv.Value.Source)).Append('\t')
                  .Append(Escape(kv.Value.Translation)).AppendLine();
            }

            var tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            try
            {
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
                throw;
            }
        }

        private static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        private static string Unescape(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    var n = s[i + 1];
                    if (n == 't') { sb.Append('\t'); i++; continue; }
                    if (n == 'n') { sb.Append('\n'); i++; continue; }
                    if (n == 'r') { sb.Append('\r'); i++; continue; }
                    if (n == '\\') { sb.Append('\\'); i++; continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
