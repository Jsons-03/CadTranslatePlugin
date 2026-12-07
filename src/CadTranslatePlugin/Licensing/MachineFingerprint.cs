using System;
using System.Collections.Generic;
using System.Management;
using System.Security.Cryptography;
using System.Text;

namespace CadTranslatePlugin.Licensing
{
    /// <summary>
    /// 本机硬件指纹：由 CPU/主板序列号/BIOS 序列号/首块物理网卡 MAC 混合哈希得到。
    /// 换机器或重装硬件后指纹变化，天然将激活码绑定到“一台机器”。
    /// </summary>
    public static class MachineFingerprint
    {
        /// <summary>生成稳定的机器码（24 位十六进制，每 4 位一组短横分隔，便于人工抄写）。</summary>
        public static string Get()
        {
            var sb = new StringBuilder();
            sb.Append(Query("Win32_Processor", "ProcessorId"));
            sb.Append('|');
            sb.Append(Query("Win32_BIOS", "SerialNumber"));
            sb.Append('|');
            sb.Append(Query("Win32_BaseBoard", "SerialNumber"));
            foreach (var mac in QueryMany("Win32_NetworkAdapterConfiguration", "MACAddress"))
            {
                if (!string.IsNullOrWhiteSpace(mac)) { sb.Append('|').Append(mac.Trim()); break; }
            }

            byte[] hash;
            using (var sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            }

            var hex = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) hex.Append(b.ToString("X2"));
            var shortHex = hex.ToString().Substring(0, 24);

            var code = new StringBuilder();
            for (int i = 0; i < shortHex.Length; i += 4)
            {
                if (i > 0) code.Append('-');
                code.Append(shortHex.Substring(i, Math.Min(4, shortHex.Length - i)));
            }
            return code.ToString();
        }

        private static string Query(string wmiClass, string property)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT " + property + " FROM " + wmiClass))
                using (var coll = searcher.Get())
                {
                    foreach (var o in coll)
                    {
                        var v = o[property]?.ToString();
                        if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
                    }
                }
            }
            catch { /* 单项失败不影响整体指纹 */ }
            return "";
        }

        private static string[] QueryMany(string wmiClass, string property)
        {
            var list = new List<string>();
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT " + property + " FROM " + wmiClass))
                using (var coll = searcher.Get())
                {
                    foreach (var o in coll)
                    {
                        var v = o[property]?.ToString();
                        if (!string.IsNullOrWhiteSpace(v)) list.Add(v.Trim());
                    }
                }
            }
            catch { }
            return list.ToArray();
        }
    }
}
