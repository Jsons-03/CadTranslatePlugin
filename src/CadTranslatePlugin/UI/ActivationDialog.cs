using System;
using System.Drawing;
using System.Windows.Forms;
using CadTranslatePlugin.Licensing;

namespace CadTranslatePlugin.UI
{
    /// <summary>
    /// 授权激活对话框：显示本机机器码，供客户发给销售方换取激活码；
    /// 粘贴激活码后点“激活”，本地验签通过即解锁。
    /// </summary>
    public sealed class ActivationDialog : Form
    {
        private readonly TextBox _machine;
        private readonly TextBox _license;
        private readonly Label _status;

        public ActivationDialog()
        {
            Text = "CAD 一键翻译插件 - 授权激活";
            UiStyle.InitForm(this);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = UiStyle.Sz(560, 320);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            var g = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                Padding = new Padding(14),
                RowCount = 6
            };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(100)));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(34))); // 机器码标签+输入
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(34))); // 复制按钮行
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(34))); // 激活码
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 提示
            g.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 状态
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(46))); // 按钮

            _machine = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, Text = LicenseManager.MachineCode };
            g.Controls.Add(new Label { Text = "本机机器码", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            g.Controls.Add(_machine, 1, 0);

            var btnCopy = new Button { Text = "复制机器码", Width = 120, Dock = DockStyle.Fill };
            btnCopy.Click += (s, e) => { Clipboard.SetText(_machine.Text); SetStatus("机器码已复制，请发给销售方换取激活码。", false); };
            var copyWrap = new FlowLayoutPanel { Dock = DockStyle.Fill };
            copyWrap.Controls.Add(btnCopy);
            g.SetColumnSpan(copyWrap, 2);
            g.Controls.Add(copyWrap, 0, 1);

            _license = new TextBox { Dock = DockStyle.Fill, Multiline = true, Height = UiStyle.S(60) };
            g.Controls.Add(new Label { Text = "激活码", Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopLeft, Padding = new Padding(0, 8, 0, 0) }, 0, 2);
            g.Controls.Add(_license, 1, 2);

            var trialLeft = LicenseManager.TrialDaysLeft();
            var trialText = trialLeft == int.MaxValue
                ? "当前状态：免费试用中（不限试用期）。"
                : (trialLeft > 0
                    ? string.Format("当前状态：免费试用中，剩余 {0} 天。", trialLeft)
                    : "当前状态：试用已结束，需激活后使用。");

            var hint = new Label
            {
                Text = "激活码由销售方根据上面的机器码签发（永久或限期）。粘贴后点“激活”。\n" +
                       trialText + "\n未激活可免费试用 " + LicenseManager.TrialDays + " 天。",
                ForeColor = Color.Gray,
                AutoSize = true,
                Dock = DockStyle.Fill
            };
            g.SetColumnSpan(hint, 2);
            g.Controls.Add(hint, 0, 3);

            _status = new Label { AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.Gray };
            g.SetColumnSpan(_status, 2);
            g.Controls.Add(_status, 0, 4);

            var btnActivate = new Button { Text = "激活", Width = 100 };
            btnActivate.Click += (s, e) => TryActivate();
            var btnCancel = new Button { Text = "取消", Width = 100, DialogResult = DialogResult.Cancel };
            var btnPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 6, 0, 0)
            };
            btnPanel.Controls.Add(btnCancel);
            btnPanel.Controls.Add(btnActivate);
            g.SetColumnSpan(btnPanel, 2);
            g.Controls.Add(btnPanel, 0, 5);

            Controls.Add(g);
        }

        private void TryActivate()
        {
            var code = _license.Text.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                SetStatus("请先粘贴激活码。", true);
                return;
            }
            if (LicenseManager.SaveLicense(code))
            {
                if (LicenseManager.IsLicensed())
                {
                    SetStatus("✔ 激活成功！本机已解锁，可正常使用。", false);
                    DialogResult = DialogResult.OK;
                }
                else
                {
                    SetStatus("✘ 激活码无效：签名不匹配、机器码不符或已过期，请核对后重试。", true);
                }
            }
            else
            {
                SetStatus("✘ 无法写入激活文件，请检查权限。", true);
            }
        }

        private void SetStatus(string text, bool error)
        {
            _status.Text = text;
            _status.ForeColor = error ? Color.Firebrick : Color.Green;
        }
    }
}
