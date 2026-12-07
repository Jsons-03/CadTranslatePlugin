using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using CadTranslatePlugin.Config;

namespace CadTranslatePlugin.Diagnostics
{
    /// <summary>
    /// 一键诊断包（v1.19）：把排查问题需要的环境信息、脱敏配置、最近日志与缓存/术语条数
    /// 打成一个 zip 放到桌面，用户直接发回即可定位问题，无需再手工收集。
    /// 密钥类字段（ApiKey / BaiduSecretKey 等）一律打码。
    /// </summary>
    public static class DiagnosticPack
    {
        private static readonly string[] SecretKeys = new[]
        {
            "ApiKey", "BaiduSecretKey", "SecretKey", "AccessKeySecret", "Token"
        };

        /// <summary>生成诊断包，返回 zip 完整路径。</summary>
        public static string Create()
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var zipPath = Path.Combine(desktop, "CAD翻译插件诊断包_" + stamp + ".zip");

            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                AddText(za, "诊断摘要.txt", BuildSummary());

                var cfgPath = Path.Combine(AppConfig.ConfigDirectory, "config.xml");
                if (File.Exists(cfgPath))
                {
                    try { AddText(za, "config.脱敏.xml", MaskSecrets(File.ReadAllText(cfgPath, Encoding.UTF8))); }
                    catch (Exception ex) { AddText(za, "config.读取失败.txt", ex.Message); }
                }
                else
                {
                    AddText(za, "config.缺失.txt", "未找到 config.xml：" + cfgPath);
                }

                AddLogs(za);
                AddCounts(za);

                // 增量翻译记录（如有）：只报告条数，内容属图纸数据，不外发
                try
                {
                    var doc = Application.DocumentManager.MdiActiveDocument;
                    if (doc != null)
                    {
                        var p = Writer.IncrementalStore.GetStorePath(doc.Name);
                        if (p != null && File.Exists(p))
                            AddText(za, "增量记录.txt",
                                "伴随文件：" + p + Environment.NewLine +
                                "记录行数：" + File.ReadAllLines(p, Encoding.UTF8).Length + Environment.NewLine +
                                "（内容含图纸译文，未打包）");
                    }
                }
                catch (Exception) { }
            }

            return zipPath;
        }

        private static string BuildSummary()
        {
            var sb = new StringBuilder();
            var asm = Assembly.GetExecutingAssembly();
            var ver = asm.GetName().Version;
            sb.AppendLine("===== CAD 一键翻译插件 诊断摘要 =====");
            sb.AppendLine("生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("插件版本：" + ver);
            sb.AppendLine("DLL 路径：" + asm.Location);
            sb.AppendLine("DLL 时间：" + (File.Exists(asm.Location) ? File.GetLastWriteTime(asm.Location).ToString("yyyy-MM-dd HH:mm:ss") : "未知"));
            sb.AppendLine("配置目录：" + AppConfig.ConfigDirectory);
            sb.AppendLine("日志目录：" + Logger.LogDirectory);

            try
            {
                var doc = Application.DocumentManager.MdiActiveDocument;
                sb.AppendLine("当前图纸：" + (doc == null ? "（无）" : doc.Name));
            }
            catch (Exception) { }

            try
            {
                sb.AppendLine("AutoCAD 版本：" + Application.Version);
            }
            catch (Exception) { }

            sb.AppendLine("操作系统：" + Environment.OSVersion);
            sb.AppendLine(".NET 框架：" + Environment.Version);
            sb.AppendLine("进程位数：" + (Environment.Is64BitProcess ? "64 位" : "32 位"));
            sb.AppendLine("机器码：" + Licensing.LicenseManager.MachineCode);
            sb.AppendLine("授权状态：" + (Licensing.LicenseManager.IsLicensed() ? "已激活" : "未激活（试用剩余 " + Licensing.LicenseManager.TrialDaysLeft() + " 天）"));

            var bundle = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Autodesk\ApplicationPlugins\CadTranslatePlugin.bundle\Contents\Windows\CadTranslatePlugin.dll");
            sb.AppendLine("bundle 安装：" + (File.Exists(bundle) ? "已安装（" + bundle + "）" : "未检测到"));
            return sb.ToString();
        }

        private static void AddLogs(ZipArchive za)
        {
            try
            {
                var dir = new DirectoryInfo(Logger.LogDirectory);
                if (!dir.Exists) { AddText(za, "logs/无日志.txt", "日志目录尚不存在：" + Logger.LogDirectory); return; }
                var files = dir.GetFiles("plugin-*.log");
                Array.Sort(files, (a, b) => b.LastWriteTime.CompareTo(a.LastWriteTime));
                var n = 0;
                foreach (var f in files)
                {
                    if (n++ >= 3) break; // 只带最近 3 个文件
                    if (f.Length > 3 * 1024 * 1024) continue;
                    AddFile(za, "logs/" + f.Name, f.FullName);
                }
            }
            catch (Exception ex)
            {
                AddText(za, "logs/收集失败.txt", ex.Message);
            }
        }

        private static void AddCounts(ZipArchive za)
        {
            var sb = new StringBuilder();
            try
            {
                var cache = Path.Combine(AppConfig.ConfigDirectory, "translation_cache.tsv");
                sb.AppendLine("翻译缓存条数：" + (File.Exists(cache) ? Math.Max(0, File.ReadAllLines(cache, Encoding.UTF8).Length - 1) : 0));
                var term = Path.Combine(AppConfig.ConfigDirectory, "terminology.tsv");
                sb.AppendLine("自定义术语条数：" + (File.Exists(term) ? Math.Max(0, File.ReadAllLines(term, Encoding.UTF8).Length) : 0));
                sb.AppendLine("缓存文件：" + cache + (File.Exists(cache) ? "（" + new FileInfo(cache).Length + " 字节）" : "（不存在）"));
            }
            catch (Exception ex) { sb.AppendLine("统计失败：" + ex.Message); }
            AddText(za, "缓存与术语.txt", sb.ToString());
        }

        private static string MaskSecrets(string xml)
        {
            var result = xml;
            foreach (var key in SecretKeys)
            {
                result = Regex.Replace(result,
                    "<" + key + ">([^<]*)</" + key + ">",
                    m => "<" + key + ">***已隐藏（长度 " + m.Groups[1].Value.Length + "）***</" + key + ">",
                    RegexOptions.IgnoreCase);
            }
            return result;
        }

        private static void AddText(ZipArchive za, string entryName, string content)
        {
            var e = za.CreateEntry(entryName.Replace('\\', '/'), CompressionLevel.Optimal);
            using (var s = e.Open())
            using (var w = new StreamWriter(s, new UTF8Encoding(false)))
                w.Write(content ?? string.Empty);
        }

        private static void AddFile(ZipArchive za, string entryName, string path)
        {
            try { za.CreateEntryFromFile(path, entryName.Replace('\\', '/'), CompressionLevel.Optimal); }
            catch (Exception) { }
        }
    }
}
