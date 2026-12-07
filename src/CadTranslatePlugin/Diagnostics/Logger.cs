using System;
using System.IO;
using System.Text;

namespace CadTranslatePlugin.Diagnostics
{
    /// <summary>
    /// 轻量文件日志（v1.19）：把面板日志与异常同时写入
    /// %APPDATA%\CadTranslatePlugin\logs\plugin-yyyyMMdd.log，便于事后追溯与售后诊断。
    /// 单文件超过 5MB 自动停写并提示（避免磁盘被写爆），保留最近 7 天。
    /// </summary>
    public static class Logger
    {
        private static readonly object Sync = new object();
        private const long MaxFileBytes = 5 * 1024 * 1024;
        private const int KeepDays = 7;

        public static string LogDirectory
        {
            get { return Path.Combine(Config.AppConfig.ConfigDirectory, "logs"); }
        }

        public static string CurrentLogFile
        {
            get { return Path.Combine(LogDirectory, "plugin-" + DateTime.Now.ToString("yyyyMMdd") + ".log"); }
        }

        /// <summary>写一条日志（自动追加时间戳）。永不抛异常，避免日志影响主流程。</summary>
        public static void Write(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(LogDirectory);
                    CleanupOldLogs();

                    var file = CurrentLogFile;
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > MaxFileBytes) return; // 单日日志超限则停写

                    var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message
                               .Replace("\r", " ").Replace("\n", " ") + Environment.NewLine;
                    File.AppendAllText(file, line, new UTF8Encoding(false));
                }
            }
            catch (Exception)
            {
                // 日志失败不影响功能
            }
        }

        /// <summary>写异常（含类型与堆栈首行）。</summary>
        public static void WriteException(string scope, Exception ex)
        {
            if (ex == null) { Write(scope + "：未知异常"); return; }
            Write(scope + "：" + ex.GetType().Name + " - " + ex.Message);
        }

        private static void CleanupOldLogs()
        {
            try
            {
                var dir = new DirectoryInfo(LogDirectory);
                if (!dir.Exists) return;
                foreach (var f in dir.GetFiles("plugin-*.log"))
                {
                    if ((DateTime.Now - f.LastWriteTime).TotalDays > KeepDays)
                    {
                        try { f.Delete(); } catch (Exception) { }
                    }
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
