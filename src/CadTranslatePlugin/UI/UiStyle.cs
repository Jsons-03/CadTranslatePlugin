using System;
using System.Drawing;
using System.Windows.Forms;

namespace CadTranslatePlugin.UI
{
    /// <summary>
    /// 统一视觉样式（仅表现层）：颜色、字体、按钮层级、窗体 DPI 初始化。
    /// 不引入第三方 UI 库，全部基于 WinForms 原生控件属性。
    /// </summary>
    internal static class UiStyle
    {
        public static readonly Color Accent = Color.FromArgb(0, 102, 204);
        public static readonly Color AccentHover = Color.FromArgb(0, 86, 172);
        public static readonly Color AccentDown = Color.FromArgb(0, 72, 143);
        public static readonly Color AccentDisabled = Color.FromArgb(198, 204, 213);
        public static readonly Color Border = Color.FromArgb(214, 218, 224);
        public static readonly Color Surface = Color.FromArgb(248, 249, 251);
        public static readonly Color TextMain = Color.FromArgb(32, 36, 44);
        public static readonly Color TextMuted = Color.FromArgb(112, 118, 128);
        public static readonly Color Ok = Color.FromArgb(22, 130, 93);
        public static readonly Color Warn = Color.FromArgb(176, 106, 0);
        public static readonly Color Err = Color.FromArgb(190, 45, 38);

        public const string UiFontName = "Microsoft YaHei";
        public const string MonoFontName = "Consolas";

        public static readonly Font FontBase = new Font(UiFontName, 9F);
        public static readonly Font FontBold = new Font(UiFontName, 9F, FontStyle.Bold);
        public static readonly Font FontTitle = new Font(UiFontName, 11.5F, FontStyle.Bold);
        public static readonly Font FontSmall = new Font(UiFontName, 8.25F);
        public static readonly Font FontMono = new Font(MonoFontName, 9F);

        private static float _scale = -1f;

        /// <summary>当前屏幕 DPI 相对 96 的缩放系数（高 DPI 下用于换算固定像素尺寸）。</summary>
        public static float ScaleFactor
        {
            get
            {
                if (_scale > 0) return _scale;
                try
                {
                    using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    {
                        _scale = g.DpiX <= 0 ? 1f : g.DpiX / 96f;
                    }
                }
                catch (Exception)
                {
                    _scale = 1f;
                }
                if (_scale < 1f) _scale = 1f;
                return _scale;
            }
        }

        /// <summary>按 DPI 换算像素尺寸。</summary>
        public static int S(int px)
        {
            return (int)Math.Round(px * ScaleFactor);
        }

        /// <summary>按 DPI 换算尺寸。</summary>
        public static Size Sz(int w, int h)
        {
            return new Size(S(w), S(h));
        }

        /// <summary>窗体统一初始化：字体 + 关闭自动缩放（尺寸统一由 S() 手工换算，避免双重缩放）。</summary>
        public static void InitForm(Form form)
        {
            form.Font = FontBase;
            form.BackColor = Color.White;
            form.AutoScaleMode = AutoScaleMode.None;
        }

        /// <summary>主操作按钮（实心强调色）。</summary>
        public static void Primary(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Accent;
            b.ForeColor = Color.White;
            b.Font = FontBold;
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            b.FlatAppearance.MouseOverBackColor = AccentHover;
            b.FlatAppearance.MouseDownBackColor = AccentDown;
            b.EnabledChanged += (s, e) =>
            {
                var btn = (Button)s;
                if (btn == null) return;
                btn.BackColor = btn.Enabled ? Accent : AccentDisabled;
                btn.ForeColor = Color.White;
            };
        }

        /// <summary>次操作按钮（白底描边）。</summary>
        public static void Secondary(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Border;
            b.BackColor = Color.White;
            b.ForeColor = TextMain;
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            b.FlatAppearance.MouseOverBackColor = Surface;
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(235, 238, 242);
        }

        /// <summary>无边框文字按钮（用于“更多操作”“设置”等辅助入口）。</summary>
        public static void Link(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Color.Transparent;
            b.ForeColor = Accent;
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            b.FlatAppearance.MouseOverBackColor = Color.Transparent;
            b.FlatAppearance.MouseDownBackColor = Color.Transparent;
        }

        /// <summary>分组框统一字体与内边距。</summary>
        public static void Group(GroupBox g)
        {
            g.Font = FontBold;
            g.ForeColor = TextMain;
            g.Padding = new Padding(10, 6, 10, 8);
            g.BackColor = Color.White;
        }

        /// <summary>灰色说明标签。</summary>
        public static Label Hint(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = false,
                Dock = DockStyle.Fill,
                ForeColor = TextMuted,
                Font = FontSmall,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }
    }
}
