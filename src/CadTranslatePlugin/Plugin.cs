using Autodesk.AutoCAD.Runtime;
using CadTranslatePlugin.Licensing;
using CadTranslatePlugin.UI;

[assembly: CommandClass(typeof(CadTranslatePlugin.Plugin))]

namespace CadTranslatePlugin
{
    /// <summary>
    /// 插件入口：注册 AutoCAD 命令。
    /// 命令：
    ///   CADTR  —— 打开主面板（一键翻译/翻译选择集/设置）
    ///   CADTRANSLATE —— 等价命令别名
    ///   CADTSETUP —— 直接打开配置对话框
    /// </summary>
    public sealed class Plugin
    {
        private static MainPalette _palette;
        private static bool _trialNagged;

        /// <summary>打开主面板（不存在则创建）。</summary>
        [CommandMethod("CADTR", CommandFlags.Session)]
        [CommandMethod("CADTRANSLATE", CommandFlags.Session)]
        public static void ShowPalette()
        {
            if (!RequireLicense()) return;
            if (_palette == null) _palette = new MainPalette();
            _palette.Show();
        }

        /// <summary>直接打开配置对话框。</summary>
        [CommandMethod("CADTSETUP", CommandFlags.Session)]
        public static void Setup()
        {
            if (!RequireLicense()) return;
            if (_palette == null) _palette = new MainPalette();
            _palette.ShowSetupOnly();
        }

        /// <summary>生成一键诊断包（v1.19）：桌面 zip，含环境/脱敏配置/最近日志。</summary>
        [CommandMethod("CADTDIAG", CommandFlags.Session)]
        public static void ExportDiagnostic()
        {
            try
            {
                var zip = Diagnostics.DiagnosticPack.Create();
                Diagnostics.Logger.Write("诊断包已生成：" + zip);
                System.Windows.Forms.MessageBox.Show(
                    "诊断包已生成：\n" + zip + "\n\n可直接把该 zip 发给技术支持排查问题（密钥已脱敏）。",
                    "一键诊断", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Information);
            }
            catch (System.Exception ex)
            {
                Diagnostics.Logger.WriteException("生成诊断包", ex);
                System.Windows.Forms.MessageBox.Show("生成诊断包失败：" + ex.Message,
                    "一键诊断", System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning);
            }
        }

        /// <summary>
        /// 授权门槛（离线机器绑定 + RSA 签名）：
        ///   已激活 → 放行；
        ///   未激活且在免费试用期内 → 放行（提示一次剩余天数与机器码）；
        ///   未激活且试用到期 → 弹出激活对话框，激活成功才放行。
        /// </summary>
        public static bool RequireLicense()
        {
            if (LicenseManager.IsLicensed()) return true;

            var left = LicenseManager.TrialDaysLeft();
            if (left > 0)
            {
                if (left != int.MaxValue && !_trialNagged)
                {
                    _trialNagged = true;
                    System.Windows.Forms.MessageBox.Show(
                        "CAD 一键翻译插件 免费试用中（剩余 " + left + " 天）。\n\n" +
                        "本机机器码：" + LicenseManager.MachineCode + "\n\n" +
                        "试用到期后需激活。把上面的机器码发给销售方即可换取激活码\n" +
                        "（设置对话框底部“授权激活…”或命令 CADTSETUP 中可随时激活）。",
                        "免费试用", System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                }
                return true;
            }

            ShowActivation();
            return LicenseManager.IsLicensed();
        }

        /// <summary>打开激活对话框（供设置里手动激活）。</summary>
        public static void ShowActivation()
        {
            using (var dlg = new ActivationDialog()) dlg.ShowDialog();
        }

        /// <summary>插件卸载时清理（可选）。AutoCAD 会在程序集卸载时调用。</summary>
        public static void Dispose()
        {
            _palette = null;
        }
    }
}
