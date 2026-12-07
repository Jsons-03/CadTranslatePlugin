using System;
using System.IO;
using CadTranslatePlugin.Config;

namespace CadTranslatePlugin.Licensing
{
    /// <summary>
    /// 授权状态管理：
    ///   - 已激活：license.lic 与 本机指纹 匹配且未过期 → 永久/按期使用。
    ///   - 未激活：启用免费试用（首次运行起 N 天），到期后弹出激活对话框。
    /// license.lic 独立存储、不随配置包导出，迁移到新机器后需重新激活（机器码不同）。
    /// </summary>
    public static class LicenseManager
    {
        private const string LicenseFileName = "license.lic";
        private const string TrialFileName = "trial.lic";

        /// <summary>免费试用天数（可在发布前调整）。</summary>
        public static int TrialDays { get; set; } = 30;

        public static string LicenseFilePath => Path.Combine(AppConfig.ConfigDirectory, LicenseFileName);
        private static string TrialFilePath => Path.Combine(AppConfig.ConfigDirectory, TrialFileName);

        /// <summary>当前机器的机器码。</summary>
        public static string MachineCode => MachineFingerprint.Get();

        public static string ReadLicense()
            => File.Exists(LicenseFilePath) ? File.ReadAllText(LicenseFilePath).Trim() : "";

        public static bool SaveLicense(string license)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.ConfigDirectory);
                File.WriteAllText(LicenseFilePath, (license ?? "").Trim());
                return true;
            }
            catch { return false; }
        }

        /// <summary>是否持有对当前机器有效、未过期的激活码。</summary>
        public static bool IsLicensed()
            => RsaLicense.Validate(ReadLicense(), LicenseKeys.PublicKey, LicenseKeys.ProductId, MachineCode, DateTime.Now);

        /// <summary>
        /// 剩余试用天数：已激活返回 int.MaxValue；试用期内返回剩余天数（&gt;0）；
        /// 试用已结束返回 0 或负数。
        /// </summary>
        public static int TrialDaysLeft()
        {
            if (IsLicensed()) return int.MaxValue;
            var start = ReadTrialStart();
            if (start == DateTime.MinValue)
            {
                start = DateTime.Now.Date;
                try
                {
                    Directory.CreateDirectory(AppConfig.ConfigDirectory);
                    File.WriteAllText(TrialFilePath, start.ToString("yyyy-MM-dd"));
                }
                catch { }
            }
            return TrialDays - (int)(DateTime.Now.Date - start).TotalDays;
        }

        private static DateTime ReadTrialStart()
        {
            try
            {
                if (File.Exists(TrialFilePath) && DateTime.TryParse(File.ReadAllText(TrialFilePath).Trim(), out var d))
                    return d.Date;
            }
            catch { }
            return DateTime.MinValue;
        }
    }
}
