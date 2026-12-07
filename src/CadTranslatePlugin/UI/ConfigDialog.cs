using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using CadTranslatePlugin.Config;
using CadTranslatePlugin.Translation;

namespace CadTranslatePlugin.UI
{
    /// <summary>
    /// 插件配置对话框（仅表现层重构，配置字段与持久化格式完全不变）：
    ///  - 接口页：引擎互斥显示（只显示当前引擎的整组参数）、API Key 显示/隐藏、可自定义模型、测试连接；
    ///  - 过滤规则页：填写实时校验 + 图层/块命中计数 + 正则合法性校验；
    ///  - 翻译对象页：按「翻译范围 / 行为选项 / 高级优化」三组分组，去掉内部代号；
    ///  - 术语表页：内置术语库 + 用户术语表格（两列、可搜索、显示条数）；
    ///  - 底部栏：保存/取消固定，导入导出与激活收进「工具」菜单，另有恢复默认与未保存提醒。
    /// </summary>
    public sealed class ConfigDialog : Form
    {
        private AppConfig _cfg;
        private readonly Terminology _term;

        private bool _loading;
        private bool _dirty;
        private bool _rebuilding;

        // 接口页
        private ComboBox _engine;
        private TextBox _apiKey;
        private Button _btnEyeKey;
        private ComboBox _model;
        private CheckBox _thinking;
        private Button _btnTestDs;
        private Label _lblTestDs;
        private GroupBox _grpDeepSeek;
        private GroupBox _grpBaidu;
        private TextBox _baiduAppId;
        private TextBox _baiduSecret;
        private Button _btnEyeSecret;
        private TextBox _baiduDomain;
        private Button _btnTestBd;
        private Label _lblTestBd;
        private ComboBox _sourceLang;
        private ComboBox _targetLang;
        private NumericUpDown _concurrency;
        private NumericUpDown _batchSize;

        // 过滤页
        private TextBox _layerWhite;
        private TextBox _layerBlack;
        private TextBox _blockWhite;
        private TextBox _skipRegex;
        private Label _hintLayerW;
        private Label _hintLayerB;
        private Label _hintBlockW;
        private Label _hintRegex;
        private CheckBox _chkSkipNum;
        private CheckBox _chkSkipSym;
        private List<string> _layerNames;
        private List<string> _blockNames;

        // 对象页
        private CheckBox _chkText, _chkMText, _chkDim, _chkAttr, _chkTable, _chkTableHeader;
        private CheckBox _chkPreview, _chkZoom, _chkCache, _chkContextGroup;
        private CheckBox _chkGuard, _chkGeom;

        // 术语页
        private readonly Dictionary<string, CheckBox> _termSetChecks = new Dictionary<string, CheckBox>();
        private CheckBox _chkForceTerm;
        private DataGridView _termGrid;
        private TextBox _termSearch;
        private Label _lblTermCount;
        private readonly List<TermRow> _termAll = new List<TermRow>();

        /// <summary>用户术语表格的一行（Source/Target 为当前界面值）。</summary>
        private sealed class TermRow
        {
            public string Source = string.Empty;
            public string Target = string.Empty;
        }

        public ConfigDialog(AppConfig config, Terminology terminology)
        {
            _cfg = config;
            _term = terminology;
            BuildUi();
            LoadValues();
            WatchChanges(this);
            _loading = false;
            _dirty = false;
        }

        // ==================== 整体框架 ====================

        private void BuildUi()
        {
            _loading = true;
            Text = "CAD 一键翻译插件 · 设置";
            UiStyle.InitForm(this);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = UiStyle.Sz(640, 700);
            MinimumSize = UiStyle.Sz(620, 560);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;

            var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
            tabs.TabPages.Add(BuildApiTab());
            tabs.TabPages.Add(BuildFilterTab());
            tabs.TabPages.Add(BuildObjectsTab());
            tabs.TabPages.Add(BuildTerminologyTab());
            Controls.Add(tabs);

            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                ColumnCount = 3,
                Padding = new Padding(10, 6, 10, 6),
                BackColor = Color.White
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(88)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(88)));

            var btnTools = new Button { Text = "工具 ▾", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
            UiStyle.Link(btnTools);

            var toolMenu = new ContextMenuStrip();
            toolMenu.Items.Add("导入配置包…", null, (s, e) => ImportConfigPackage());
            toolMenu.Items.Add("导出配置包（.zip）…", null, (s, e) => ExportConfigPackage());
            toolMenu.Items.Add("导出完整迁移安装包（.zip）…", null, (s, e) => ExportInstallPackage());
            toolMenu.Items.Add(new ToolStripSeparator());
            toolMenu.Items.Add("授权激活…", null, (s, e) => Plugin.ShowActivation());
            toolMenu.Items.Add(new ToolStripSeparator());
            toolMenu.Items.Add("恢复默认设置…", null, (s, e) => RestoreDefaults());
            btnTools.Click += (s, e) => toolMenu.Show(btnTools, new Point(0, btnTools.Height));

            var btnCancel = new Button { Text = "取消", Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel, Margin = new Padding(6, 0, 0, 0) };
            UiStyle.Secondary(btnCancel);
            var btnSave = new Button { Text = "保存", Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0) };
            UiStyle.Primary(btnSave);
            btnSave.Click += (s, e) =>
            {
                if (SaveValues()) Close();
            };

            bar.Controls.Add(btnTools, 0, 0);
            bar.Controls.Add(btnSave, 1, 0);
            bar.Controls.Add(btnCancel, 2, 0);
            Controls.Add(bar);

            FormClosing += OnFormClosing;
        }

        // ==================== 接口页 ====================

        private TabPage BuildApiTab()
        {
            var page = new TabPage("接口");
            page.BackColor = Color.White;
            page.Padding = new Padding(10);

            var outer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                AutoScroll = true,
                BackColor = Color.White
            };
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // 引擎选择
            var engineRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = UiStyle.S(36), ColumnCount = 2, AutoSize = false };
            engineRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(84)));
            engineRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            engineRow.Controls.Add(FieldLabel("翻译引擎"), 0, 0);
            _engine = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
            _engine.Items.AddRange(new object[] { "DeepSeek", "百度翻译" });
            _engine.SelectedIndexChanged += (s, e) => ApplyEngineSwitch();
            engineRow.Controls.Add(_engine, 1, 0);

            // DeepSeek 组
            _grpDeepSeek = new GroupBox { Text = "DeepSeek（大模型翻译）", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 8, 0, 0) };
            UiStyle.Group(_grpDeepSeek);
            var gDs = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, RowCount = 4, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 4, 0, 0) };
            gDs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(84)));
            gDs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            gDs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(76)));

            _apiKey = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
            _btnEyeKey = new Button { Text = "显示", Dock = DockStyle.Fill, Font = UiStyle.FontSmall };
            UiStyle.Secondary(_btnEyeKey);
            _btnEyeKey.Click += (s, e) =>
            {
                _apiKey.UseSystemPasswordChar = !_apiKey.UseSystemPasswordChar;
                _btnEyeKey.Text = _apiKey.UseSystemPasswordChar ? "显示" : "隐藏";
            };
            gDs.Controls.Add(FieldLabel("API Key"), 0, 0);
            gDs.Controls.Add(_apiKey, 1, 0);
            gDs.Controls.Add(_btnEyeKey, 2, 0);

            _model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
            _model.Items.AddRange(new object[] { "deepseek-flash", "deepseek-v4-pro" });
            gDs.Controls.Add(FieldLabel("模型"), 0, 1);
            gDs.Controls.Add(_model, 1, 1);
            gDs.SetColumnSpan(_model, 2);

            _thinking = new CheckBox { Text = "使用思考模式（仅 deepseek-v4-pro 有效）", AutoSize = true, Dock = DockStyle.Fill };
            gDs.Controls.Add(_thinking, 1, 2);
            gDs.SetColumnSpan(_thinking, 2);
            gDs.Controls.Add(FieldLabel(string.Empty), 0, 2);

            _btnTestDs = new Button { Text = "测试连接", Dock = DockStyle.Fill, Font = UiStyle.FontSmall };
            UiStyle.Secondary(_btnTestDs);
            _btnTestDs.Click += (s, e) => TestConnection(false);
            _lblTestDs = new Label { Text = "未测试", Dock = DockStyle.Fill, ForeColor = UiStyle.TextMuted, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            gDs.Controls.Add(FieldLabel("连接测试"), 0, 3);
            gDs.Controls.Add(_lblTestDs, 1, 3);
            gDs.Controls.Add(_btnTestDs, 2, 3);
            _grpDeepSeek.Controls.Add(gDs);

            // 百度组
            _grpBaidu = new GroupBox { Text = "百度翻译（机器翻译）", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 8, 0, 0) };
            UiStyle.Group(_grpBaidu);
            var gBd = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, RowCount = 4, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 4, 0, 0) };
            gBd.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(84)));
            gBd.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            gBd.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(76)));

            _baiduAppId = new TextBox { Dock = DockStyle.Fill };
            gBd.Controls.Add(FieldLabel("AppID"), 0, 0);
            gBd.Controls.Add(_baiduAppId, 1, 0);
            gBd.SetColumnSpan(_baiduAppId, 2);

            _baiduSecret = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
            _btnEyeSecret = new Button { Text = "显示", Dock = DockStyle.Fill, Font = UiStyle.FontSmall };
            UiStyle.Secondary(_btnEyeSecret);
            _btnEyeSecret.Click += (s, e) =>
            {
                _baiduSecret.UseSystemPasswordChar = !_baiduSecret.UseSystemPasswordChar;
                _btnEyeSecret.Text = _baiduSecret.UseSystemPasswordChar ? "显示" : "隐藏";
            };
            gBd.Controls.Add(FieldLabel("密钥"), 0, 1);
            gBd.Controls.Add(_baiduSecret, 1, 1);
            gBd.Controls.Add(_btnEyeSecret, 2, 1);

            _baiduDomain = new TextBox { Dock = DockStyle.Fill };
            gBd.Controls.Add(FieldLabel("专业领域"), 0, 2);
            gBd.Controls.Add(_baiduDomain, 1, 2);
            gBd.Controls.Add(new Label { Text = "如 mechanics，需在百度控制台开通", Dock = DockStyle.Fill, ForeColor = UiStyle.TextMuted, Font = UiStyle.FontSmall, AutoEllipsis = true }, 2, 2);

            _btnTestBd = new Button { Text = "测试连接", Dock = DockStyle.Fill, Font = UiStyle.FontSmall };
            UiStyle.Secondary(_btnTestBd);
            _btnTestBd.Click += (s, e) => TestConnection(true);
            _lblTestBd = new Label { Text = "未测试", Dock = DockStyle.Fill, ForeColor = UiStyle.TextMuted, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            gBd.Controls.Add(FieldLabel("连接测试"), 0, 3);
            gBd.Controls.Add(_lblTestBd, 1, 3);
            gBd.Controls.Add(_btnTestBd, 2, 3);
            _grpBaidu.Controls.Add(gBd);

            // 语言与性能组
            var grpLang = new GroupBox { Text = "语言与性能", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 8, 0, 0) };
            UiStyle.Group(grpLang);
            var gLang = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 4, RowCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 4, 0, 0) };
            gLang.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(84)));
            gLang.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            gLang.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(84)));
            gLang.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

            _sourceLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _sourceLang.Items.AddRange(new object[] { "中文", "English", "Русский", "Français", "Español", "日本語", "한국어" });
            _targetLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _targetLang.Items.AddRange(new object[] { "English", "中文", "Русский", "Français", "Español", "Português (Brasil)", "日本語", "한국어" });
            _concurrency = new NumericUpDown { Minimum = 1, Maximum = 16, Dock = DockStyle.Fill };
            _batchSize = new NumericUpDown { Minimum = 1, Maximum = 300, Dock = DockStyle.Fill };

            gLang.Controls.Add(FieldLabel("源语言"), 0, 0);
            gLang.Controls.Add(_sourceLang, 1, 0);
            gLang.Controls.Add(FieldLabel("目标语言"), 2, 0);
            gLang.Controls.Add(_targetLang, 3, 0);
            gLang.Controls.Add(FieldLabel("并发请求数"), 0, 1);
            gLang.Controls.Add(_concurrency, 1, 1);
            gLang.Controls.Add(FieldLabel("每批条数"), 2, 1);
            gLang.Controls.Add(_batchSize, 3, 1);
            grpLang.Controls.Add(gLang);

            var tip = new Label
            {
                Text = "配置保存在：" + AppConfig.ConfigFilePath + "\nAPI Key 使用 Windows 当前用户凭据加密后落盘；导出的配置包不含任何凭据。",
                Dock = DockStyle.Top,
                AutoSize = true,
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                Margin = new Padding(0, 8, 0, 8)
            };

            outer.Controls.Add(engineRow);
            outer.Controls.Add(_grpDeepSeek);
            outer.Controls.Add(_grpBaidu);
            outer.Controls.Add(grpLang);
            outer.Controls.Add(tip);
            page.Controls.Add(outer);
            return page;
        }

        private static Label FieldLabel(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = UiStyle.TextMain,
                Margin = new Padding(0, 4, 6, 4)
            };
        }

        /// <summary>引擎切换：只显示当前引擎的整组参数，另一组整体隐藏。</summary>
        private void ApplyEngineSwitch()
        {
            var isBaidu = IsBaiduSelected();
            if (_grpDeepSeek != null) _grpDeepSeek.Visible = !isBaidu;
            if (_grpBaidu != null) _grpBaidu.Visible = isBaidu;
        }

        private bool IsBaiduSelected()
        {
            return _engine != null && string.Equals(_engine.SelectedItem == null ? null : _engine.SelectedItem.ToString(), "百度翻译", StringComparison.Ordinal);
        }

        // ==================== 测试连接 ====================

        private void TestConnection(bool baidu)
        {
            var cfg = BuildConfigFromUi();
            var label = baidu ? _lblTestBd : _lblTestDs;
            var button = baidu ? _btnTestBd : _btnTestDs;
            if (_cfg == null || label == null || button == null) return;

            if (baidu)
            {
                if (string.IsNullOrWhiteSpace(cfg.BaiduAppId) || string.IsNullOrWhiteSpace(cfg.BaiduSecretKey))
                {
                    label.Text = "请先填写 AppID 与密钥";
                    label.ForeColor = UiStyle.Err;
                    return;
                }
            }
            else if (string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                label.Text = "请先填写 API Key";
                label.ForeColor = UiStyle.Err;
                return;
            }

            label.Text = "测试中…";
            label.ForeColor = UiStyle.TextMuted;
            button.Enabled = false;

            Task.Run(() =>
            {
                var ok = false;
                var text = string.Empty;
                try
                {
                    ITranslationEngine engine = baidu
                        ? (ITranslationEngine)new BaiduTranslateClient(cfg)
                        : (ITranslationEngine)new DeepSeekClient(cfg, _term);
                    using (engine)
                    {
                        var map = engine.TranslateAsync(new List<string> { "回转窑" }, null, CancellationToken.None)
                                        .GetAwaiter().GetResult();
                        var sample = string.Empty;
                        if (map != null)
                        {
                            foreach (var v in map.Values)
                            {
                                if (!string.IsNullOrWhiteSpace(v)) { sample = v; break; }
                            }
                        }
                        ok = sample.Length > 0;
                        text = ok ? ("连接成功：" + sample) : "连接失败：引擎未返回译文";
                    }
                }
                catch (Exception ex)
                {
                    ok = false;
                    text = "连接失败：" + ex.Message;
                }

                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        label.Text = Cut(text, 80);
                        label.ForeColor = ok ? UiStyle.Ok : UiStyle.Err;
                        button.Enabled = true;
                    }));
                }
                catch (Exception)
                {
                    // 窗体已关闭，忽略
                }
            });
        }

        /// <summary>把当前界面值组装成临时配置（用于测试连接，不落盘、不改动真实配置）。</summary>
        private AppConfig BuildConfigFromUi()
        {
            var c = new AppConfig
            {
                BaseUrl = _cfg.BaseUrl,
                Temperature = _cfg.Temperature,
                MaxRetries = 1,
                TimeoutSeconds = 20,
                TranslationEngine = IsBaiduSelected() ? "Baidu" : "DeepSeek",
                ApiKey = _apiKey.Text.Trim(),
                Model = ModelText(),
                UseThinking = _thinking.Checked,
                BaiduAppId = _baiduAppId.Text.Trim(),
                BaiduSecretKey = _baiduSecret.Text.Trim(),
                BaiduDomain = _baiduDomain.Text.Trim(),
                SourceLanguage = LangText(_sourceLang, "中文"),
                TargetLanguage = LangText(_targetLang, "English"),
                MaxConcurrency = 1,
                BatchSize = 1,
                EnabledTermSets = _cfg.EnabledTermSets,
                ForceTermReplace = _cfg.ForceTermReplace,
                UseTranslationCache = false,
                GuardSpecTokens = false,
                UseGeomExtentsFit = false,
                ChunkSize = _cfg.ChunkSize,
                MaxRequestsPerSecond = _cfg.MaxRequestsPerSecond,
                MinRequestIntervalMs = _cfg.MinRequestIntervalMs
            };
            return c;
        }

        private string ModelText()
        {
            var t = _model.Text == null ? string.Empty : _model.Text.Trim();
            return t.Length == 0 ? "deepseek-flash" : t;
        }

        private static string LangText(ComboBox box, string fallback)
        {
            var v = box.SelectedItem == null ? null : box.SelectedItem.ToString();
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        // ==================== 过滤规则页 ====================

        private TabPage BuildFilterTab()
        {
            var page = new TabPage("过滤规则");
            page.BackColor = Color.White;
            page.Padding = new Padding(12);

            var g = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 6, BackColor = Color.White };
            // v1.16：标签列与提示列改为自适应宽度。原来固定 124px / 176px，
            // “图层白名单（; 分隔）”这类 9~10 字标签会折行且第二行被单元格裁掉（“隔”字看不见）；
            // 自适应后无论字体/DPI/文案长短都不会截断。
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _layerWhite = new TextBox { Dock = DockStyle.Fill };
            _layerBlack = new TextBox { Dock = DockStyle.Fill };
            _blockWhite = new TextBox { Dock = DockStyle.Fill };
            _skipRegex = new TextBox { Dock = DockStyle.Fill };
            _hintLayerW = UiStyle.Hint("未限制（全部图层）");
            _hintLayerB = UiStyle.Hint("未排除图层");
            _hintBlockW = UiStyle.Hint("未限制（全部块）");
            _hintRegex = UiStyle.Hint("未设置跳过规则");

            _layerWhite.TextChanged += (s, e) => RefreshFilterHints();
            _layerBlack.TextChanged += (s, e) => RefreshFilterHints();
            _blockWhite.TextChanged += (s, e) => RefreshFilterHints();
            _skipRegex.TextChanged += (s, e) => RefreshFilterHints();

            AddFilterRow(g, 0, "图层白名单（; 分隔）", _layerWhite, _hintLayerW);
            AddFilterRow(g, 1, "图层黑名单（; 分隔）", _layerBlack, _hintLayerB);
            AddFilterRow(g, 2, "块名白名单（; 分隔）", _blockWhite, _hintBlockW);
            AddFilterRow(g, 3, "跳过正则（; 分隔）", _skipRegex, _hintRegex);

            _chkSkipNum = new CheckBox { Text = "跳过纯数字文本（如 \"2024\"、\"1250\"）", AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
            _chkSkipSym = new CheckBox { Text = "跳过纯符号文本（如 \"----\"、\"※\"）", AutoSize = true, Dock = DockStyle.Fill };
            g.Controls.Add(_chkSkipNum, 1, 4);
            g.SetColumnSpan(_chkSkipNum, 2);
            g.Controls.Add(_chkSkipSym, 1, 5);
            g.SetColumnSpan(_chkSkipSym, 2);

            var tip = new Label
            {
                Text = "白名单留空表示不限制；命中数量按当前图纸实时统计。规则只影响“哪些文本送去翻译”，不改动图纸内容。",
                Dock = DockStyle.Bottom,
                AutoSize = true,
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                Padding = new Padding(0, 8, 0, 0)
            };
            page.Controls.Add(g);
            page.Controls.Add(tip);
            return page;
        }

        private static void AddFilterRow(TableLayoutPanel g, int row, string label, TextBox box, Label hint)
        {
            // 标签与提示都按文字实际宽度布局（单行、不折行、不裁字）
            var lbl = FieldLabel(label);
            lbl.AutoSize = true;
            lbl.Dock = DockStyle.None;
            lbl.Anchor = AnchorStyles.Left;
            lbl.Margin = new Padding(0, 4, 8, 4);

            hint.AutoSize = true;
            hint.Dock = DockStyle.None;
            hint.Anchor = AnchorStyles.Left;
            hint.Margin = new Padding(8, 4, 0, 4);

            g.Controls.Add(lbl, 0, row);
            g.Controls.Add(box, 1, row);
            g.Controls.Add(hint, 2, row);
        }

        /// <summary>实时校验过滤规则：给出图层/块命中数量与正则合法性。</summary>
        private void RefreshFilterHints()
        {
            if (_hintLayerW == null) return;
            if (_layerNames == null) _layerNames = ReadSymbolNames(true);
            if (_blockNames == null) _blockNames = ReadSymbolNames(false);

            var white = SplitNames(_layerWhite.Text);
            var black = SplitNames(_layerBlack.Text);
            _hintLayerW.Text = DescribeNames(white, _layerNames, "图层", true);
            _hintLayerW.ForeColor = UiStyle.TextMuted;
            _hintLayerB.Text = DescribeNames(black, _layerNames, "图层", false);
            _hintLayerB.ForeColor = UiStyle.TextMuted;

            var blocks = SplitNames(_blockWhite.Text);
            _hintBlockW.Text = DescribeNames(blocks, _blockNames, "块", true);
            _hintBlockW.ForeColor = UiStyle.TextMuted;

            var bad = false;
            _hintRegex.Text = DescribeRegex(_skipRegex.Text, out bad);
            _hintRegex.ForeColor = bad ? UiStyle.Err : UiStyle.TextMuted;
        }

        private static List<string> SplitNames(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var part in raw.Split(new[] { ';', '；', ',', '，' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = part.Trim();
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }

        private static string DescribeNames(List<string> names, List<string> all, string unit, bool whitelist)
        {
            if (names.Count == 0) return whitelist ? ("未限制（全部" + unit + "）") : ("未排除" + unit);
            var matched = 0;
            foreach (var n in names)
            {
                foreach (var a in all)
                {
                    if (string.Equals(a, n, StringComparison.OrdinalIgnoreCase)) { matched++; break; }
                }
            }
            if (all.Count == 0) return string.Format("{0} 项（当前图纸不可用，无法统计）", names.Count);
            return string.Format("{0} 项 · 匹配 {1} / 共 {2} 个{3}", names.Count, matched, all.Count, unit);
        }

        private static string DescribeRegex(string raw, out bool invalid)
        {
            invalid = false;
            var parts = SplitNames(raw);
            if (parts.Count == 0) return "未设置跳过规则";
            for (var i = 0; i < parts.Count; i++)
            {
                try
                {
                    new Regex(parts[i]);
                }
                catch (ArgumentException ex)
                {
                    invalid = true;
                    return string.Format("第 {0} 项无效：{1}", i + 1, ex.Message);
                }
            }
            return string.Format("有效 {0} 项规则", parts.Count);
        }

        /// <summary>读取当前图纸的图层名或块名（只读，不修改图纸）。</summary>
        private static List<string> ReadSymbolNames(bool layers)
        {
            var list = new List<string>();
            try
            {
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc == null) return list;
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    if (layers)
                    {
                        var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                        foreach (ObjectId id in lt)
                        {
                            var rec = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                            list.Add(rec.Name);
                        }
                    }
                    else
                    {
                        var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                        foreach (ObjectId id in bt)
                        {
                            var rec = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                            if (!rec.IsLayout) list.Add(rec.Name);
                        }
                    }
                    tr.Commit();
                }
            }
            catch (Exception)
            {
                // 图形未打开或事务失败时返回空列表（提示“无法统计”）
            }
            return list;
        }

        // ==================== 翻译对象页 ====================

        private TabPage BuildObjectsTab()
        {
            var page = new TabPage("翻译对象");
            page.BackColor = Color.White;
            page.Padding = new Padding(10);

            var outer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, BackColor = Color.White };
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _chkText = new CheckBox { Text = "单行文字（TEXT）", AutoSize = true };
            _chkMText = new CheckBox { Text = "多行文字（MTEXT）", AutoSize = true };
            _chkDim = new CheckBox { Text = "尺寸标注中的文字", AutoSize = true };
            _chkAttr = new CheckBox { Text = "图框 / 标题栏 / 图例属性", AutoSize = true };
            _chkTable = new CheckBox { Text = "明细表单元格（TABLE）", AutoSize = true };
            _chkTableHeader = new CheckBox { Text = "同时翻译表头（第一行）", AutoSize = true };

            _chkPreview = new CheckBox { Text = "翻译前弹出「翻译范围确认」", AutoSize = true };
            _chkZoom = new CheckBox { Text = "完成后缩放到被修改的实体", AutoSize = true };
            _chkCache = new CheckBox { Text = "重复原文使用本地缓存（省 API 费用）", AutoSize = true };
            _chkContextGroup = new CheckBox { Text = "按上下文分组翻译（图框/图层/表格）", AutoSize = true };

            _chkGuard = new CheckBox { Text = "校验并回填单位 / 材料牌号 / 规格代号", AutoSize = true };
            _chkGeom = new CheckBox { Text = "按实体真实包围盒做排版适配", AutoSize = true };

            outer.Controls.Add(BuildGroup("翻译范围", new Control[] { _chkText, _chkMText, _chkDim, _chkAttr, _chkTable, _chkTableHeader }, 2));
            outer.Controls.Add(BuildGroup("行为选项", new Control[] { _chkPreview, _chkZoom, _chkCache, _chkContextGroup }, 2));
            outer.Controls.Add(BuildGroup("高级优化", new Control[] { _chkGuard, _chkGeom }, 1));

            var tip = new Label
            {
                Text = "限流已内置：默认每秒最多 5 次请求、请求间隔 ≥ 200ms；如需调整可编辑 config.xml 的 MaxRequestsPerSecond / MinRequestIntervalMs。",
                Dock = DockStyle.Top,
                AutoSize = true,
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                Padding = new Padding(2, 10, 2, 2)
            };
            outer.Controls.Add(tip);
            page.Controls.Add(outer);
            return page;
        }

        private static GroupBox BuildGroup(string title, Control[] items, int columns)
        {
            var gb = new GroupBox
            {
                Text = title,
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 4, 0, 8)
            };
            UiStyle.Group(gb);
            var g = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = columns,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(2, 6, 2, 2)
            };
            for (var i = 0; i < columns; i++) g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100.0f / columns));
            var row = 0;
            var col = 0;
            foreach (var it in items)
            {
                it.Dock = DockStyle.Fill;
                it.Margin = new Padding(2, 2, 2, 2);
                g.Controls.Add(it, col, row);
                col++;
                if (col >= columns) { col = 0; row++; }
            }
            gb.Controls.Add(g);
            return gb;
        }

        // ==================== 术语表页 ====================

        private TabPage BuildTerminologyTab()
        {
            var page = new TabPage("术语表");
            page.BackColor = Color.White;
            page.Padding = new Padding(10);

            var outer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Color.White };
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // 内置库
            outer.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(36))); // 搜索/统计
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // 表格
            outer.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(40)));  // 导入导出

            var top = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(0, 2, 0, 4)
            };
            var lblBuiltin = new Label { Text = "内置术语库：", AutoSize = true, ForeColor = UiStyle.TextMain, Margin = new Padding(0, 6, 4, 0) };
            top.Controls.Add(lblBuiltin);
            foreach (var set in _term.Sets)
            {
                if (!set.Builtin) continue;
                var ck = new CheckBox
                {
                    Text = string.Format("{0}（{1} 条）", set.DisplayName, set.Count),
                    AutoSize = true,
                    Tag = set.Key,
                    Margin = new Padding(4, 4, 10, 0)
                };
                ck.CheckedChanged += (s, e) => ApplyTermSetLabel((CheckBox)s);
                _termSetChecks[set.Key] = ck;
                top.Controls.Add(ck);
            }
            _chkForceTerm = new CheckBox { Text = "术语后置强制替换", AutoSize = true, Tag = "force", Margin = new Padding(4, 4, 0, 0) };
            top.Controls.Add(_chkForceTerm);

            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(150)));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(88)));
            _termSearch = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 6, 4) };
            var lblSearch = new Label { Text = "搜索原文/译文", AutoSize = false, Dock = DockStyle.Fill, ForeColor = UiStyle.TextMuted, Font = UiStyle.FontSmall, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 6, 6, 4) };
            searchRow.Controls.Add(_termSearch, 0, 0);
            searchRow.Controls.Add(lblSearch, 1, 0);
            var btnAdd = new Button { Text = "新增一行", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(0, 5, 0, 3) };
            UiStyle.Secondary(btnAdd);
            btnAdd.Click += (s, e) => AddTermRow();
            searchRow.Controls.Add(btnAdd, 2, 0);
            _termSearch.TextChanged += (s, e) => RebuildTermGrid();

            _termGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };
            _termGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "原文（中文）", FillWeight = 50 });
            _termGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "译文", FillWeight = 50 });
            _termGrid.CellValueChanged += (s, e) => OnTermCellChanged(e);
            _termGrid.RowsRemoved += (s, e) => UpdateTermCount();

            _lblTermCount = new Label
            {
                Text = "用户术语 0 条",
                Dock = DockStyle.Fill,
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                TextAlign = ContentAlignment.MiddleLeft
            };

            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(100)));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(100)));
            bottom.Controls.Add(_lblTermCount, 0, 0);
            var btnImport = new Button { Text = "导入术语", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(0, 6, 6, 4) };
            UiStyle.Secondary(btnImport);
            btnImport.Click += (s, e) => ImportTerms();
            var btnExport = new Button { Text = "导出术语", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(0, 6, 0, 4) };
            UiStyle.Secondary(btnExport);
            btnExport.Click += (s, e) => ExportTerms();
            bottom.Controls.Add(btnImport, 1, 0);
            bottom.Controls.Add(btnExport, 2, 0);

            outer.Controls.Add(top, 0, 0);
            outer.Controls.Add(searchRow, 0, 1);
            outer.Controls.Add(_termGrid, 0, 2);
            outer.Controls.Add(bottom, 0, 3);
            page.Controls.Add(outer);
            return page;
        }

        private void ApplyTermSetLabel(CheckBox ck)
        {
            ck.Text = string.Format("{0}（{1} 条）", DisplayOf(ck), CountOf(ck));
        }

        private string DisplayOf(CheckBox ck)
        {
            var set = FindSet(ck);
            return set != null ? set.DisplayName : (ck.Tag == null ? string.Empty : ck.Tag.ToString());
        }

        private int CountOf(CheckBox ck)
        {
            var set = FindSet(ck);
            return set != null ? set.Count : 0;
        }

        private Terminology.TermSet FindSet(CheckBox ck)
        {
            if (ck == null || ck.Tag == null) return null;
            var key = ck.Tag.ToString();
            foreach (var set in _term.Sets)
            {
                if (string.Equals(set.Key, key, StringComparison.OrdinalIgnoreCase)) return set;
            }
            return null;
        }

        private void LoadTermRows()
        {
            _termAll.Clear();
            foreach (var kv in _term.Items)
            {
                var row = new TermRow();
                row.Source = kv.Key;
                row.Target = kv.Value;
                _termAll.Add(row);
            }
        }

        private void RebuildTermGrid()
        {
            if (_termGrid == null) return;
            _rebuilding = true;
            try
            {
                var keyword = _termSearch == null ? string.Empty : _termSearch.Text.Trim();
                _termGrid.Rows.Clear();
                foreach (var tr in _termAll)
                {
                    if (keyword.Length > 0 && !Matches(tr, keyword)) continue;
                    var idx = _termGrid.Rows.Add(tr.Source, tr.Target);
                    _termGrid.Rows[idx].Tag = tr;
                }
            }
            finally
            {
                _rebuilding = false;
            }
            UpdateTermCount();
        }

        private static bool Matches(TermRow tr, string keyword)
        {
            if (tr == null) return false;
            return (tr.Source != null && tr.Source.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                || (tr.Target != null && tr.Target.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void UpdateTermCount()
        {
            if (_lblTermCount == null) return;
            var shown = _termGrid == null ? 0 : _termGrid.Rows.Count;
            _lblTermCount.Text = string.Format("用户术语 {0} 条 · 当前显示 {1} 条", _termAll.Count, shown);
        }

        private void OnTermCellChanged(DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || _termGrid == null) return;
            var row = _termGrid.Rows[e.RowIndex];
            var tr = row.Tag as TermRow;
            if (tr == null) return;
            var s = CellText(row, 0);
            var t = CellText(row, 1);
            tr.Source = s;
            tr.Target = t;
            UpdateTermCount();
        }

        private static string CellText(DataGridViewRow row, int index)
        {
            var v = row.Cells[index].Value;
            return v == null ? string.Empty : v.ToString().Trim();
        }

        private void AddTermRow()
        {
            var tr = new TermRow();
            tr.Source = string.Empty;
            tr.Target = string.Empty;
            _termAll.Add(tr);
            _termGrid.Rows.Add(string.Empty, string.Empty);
            var idx = _termGrid.Rows.Count - 1;
            _termGrid.Rows[idx].Tag = tr;
            _termGrid.CurrentCell = _termGrid.Rows[idx].Cells[0];
            _termGrid.BeginEdit(true);
            UpdateTermCount();
        }

        /// <summary>把术语表格提交前的编辑先写回内存模型，避免搜索过滤丢改动。</summary>
        private void CommitTermEdits()
        {
            if (_termGrid == null) return;
            try
            {
                _termGrid.EndEdit();
                foreach (DataGridViewRow row in _termGrid.Rows)
                {
                    var tr = row.Tag as TermRow;
                    if (tr == null) continue;
                    tr.Source = CellText(row, 0);
                    tr.Target = CellText(row, 1);
                }
            }
            catch (Exception)
            {
                // 编辑提交失败不阻断保存流程
            }
        }

        private void ExportTerms()
        {
            CommitTermEdits();
            using (var dlg = new SaveFileDialog { Filter = "术语文件 (*.tsv;*.txt)|*.tsv;*.txt", FileName = "terminology.tsv" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var sb = new StringBuilder();
                    foreach (var tr in _termAll)
                    {
                        if (string.IsNullOrWhiteSpace(tr.Source)) continue;
                        sb.Append(tr.Source).Append('\t').Append(tr.Target).AppendLine();
                    }
                    System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    MessageBox.Show("导出失败：" + ex.Message, "术语表", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void ImportTerms()
        {
            using (var dlg = new OpenFileDialog { Filter = "术语文件 (*.tsv;*.csv;*.txt)|*.tsv;*.csv;*.txt" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    CommitTermEdits();
                    var imported = 0;
                    foreach (var raw in System.IO.File.ReadAllLines(dlg.FileName, Encoding.UTF8))
                    {
                        var line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        var idx = line.IndexOf('\t');
                        if (idx < 0) idx = line.IndexOf(',');
                        if (idx <= 0) continue;
                        var src = line.Substring(0, idx).Trim();
                        var tgt = line.Substring(idx + 1).Trim();
                        if (src.Length == 0) continue;
                        UpsertTerm(src, tgt);
                        imported++;
                    }
                    RebuildTermGrid();
                    if (imported > 0)
                    {
                        _dirty = true;
                        MessageBox.Show("已导入 " + imported + " 条术语（保存后生效）。", "术语表", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show("未找到可导入的术语（需“原文<TAB>译文”格式）。", "术语表", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("导入失败：" + ex.Message, "术语表", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void UpsertTerm(string source, string target)
        {
            foreach (var tr in _termAll)
            {
                if (string.Equals(tr.Source, source, StringComparison.OrdinalIgnoreCase))
                {
                    tr.Target = target;
                    return;
                }
            }
            var row = new TermRow();
            row.Source = source;
            row.Target = target;
            _termAll.Add(row);
        }

        // ==================== 载入 / 保存 ====================

        private void LoadValues()
        {
            _loading = true;
            ApplyConfigToUi(_cfg);
            LoadTermRows();
            RebuildTermGrid();
            RefreshFilterHints();
            _loading = false;
        }

        /// <summary>把一份配置映射到界面（不写回 _cfg）。</summary>
        private void ApplyConfigToUi(AppConfig cfg)
        {
            _engine.SelectedItem = _engine.Items.Contains(cfg.TranslationEngine)
                ? cfg.TranslationEngine
                : (string.Equals(cfg.TranslationEngine, "Baidu", StringComparison.OrdinalIgnoreCase) ? "百度翻译" : "DeepSeek");
            ApplyEngineSwitch();

            _apiKey.Text = cfg.ApiKey;
            _model.Text = string.IsNullOrEmpty(cfg.Model) ? "deepseek-flash" : cfg.Model;
            _thinking.Checked = cfg.UseThinking;
            _baiduAppId.Text = cfg.BaiduAppId;
            _baiduSecret.Text = cfg.BaiduSecretKey;
            _baiduDomain.Text = cfg.BaiduDomain;
            _sourceLang.SelectedItem = _sourceLang.Items.Contains(cfg.SourceLanguage) ? cfg.SourceLanguage : "中文";
            _targetLang.SelectedItem = _targetLang.Items.Contains(cfg.TargetLanguage) ? cfg.TargetLanguage : "English";
            _concurrency.Value = Clamp(cfg.MaxConcurrency, 1, 16);
            _batchSize.Value = Clamp(cfg.BatchSize, 1, 300);

            _layerWhite.Text = cfg.LayerWhitelist;
            _layerBlack.Text = cfg.LayerBlacklist;
            _blockWhite.Text = cfg.BlockWhitelist;
            _skipRegex.Text = cfg.SkipRegex;
            _chkSkipNum.Checked = cfg.SkipNumericOnly;
            _chkSkipSym.Checked = cfg.SkipSymbolOnly;

            _chkText.Checked = cfg.TranslateText;
            _chkMText.Checked = cfg.TranslateMText;
            _chkDim.Checked = cfg.TranslateDimension;
            _chkAttr.Checked = cfg.TranslateAttribute;
            _chkTable.Checked = cfg.TranslateTable;
            _chkTableHeader.Checked = cfg.TranslateTableHeader;
            _chkPreview.Checked = cfg.ShowPreview;
            _chkZoom.Checked = cfg.ZoomToModified;
            _chkCache.Checked = cfg.UseTranslationCache;
            _chkContextGroup.Checked = cfg.UseContextGrouping;
            _chkGuard.Checked = cfg.GuardSpecTokens;
            _chkGeom.Checked = cfg.UseGeomExtentsFit;

            var enabled = new HashSet<string>(EnabledSetKeys(cfg), StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _termSetChecks) kv.Value.Checked = enabled.Contains(kv.Key);
            _chkForceTerm.Checked = cfg.ForceTermReplace;

            RefreshFilterHints();
        }

        private static decimal Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static IEnumerable<string> EnabledSetKeys(AppConfig cfg)
        {
            var raw = cfg.EnabledTermSets == null ? string.Empty : cfg.EnabledTermSets;
            return raw.Split(new[] { ';', '；', ',' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>保存：写回 _cfg（字段名与旧版完全一致）并落盘。返回是否成功。</summary>
        private bool SaveValues()
        {
            var invalid = new List<string>();
            var bad = false;
            DescribeRegex(_skipRegex.Text, out bad);
            if (bad) invalid.Add("跳过正则有语法错误，相关规则会被忽略");

            _cfg.TranslationEngine = IsBaiduSelected() ? "Baidu" : "DeepSeek";
            _cfg.ApiKey = _apiKey.Text.Trim();
            _cfg.Model = ModelText();
            _cfg.UseThinking = _thinking.Checked;
            _cfg.BaiduAppId = _baiduAppId.Text.Trim();
            _cfg.BaiduSecretKey = _baiduSecret.Text.Trim();
            _cfg.BaiduDomain = _baiduDomain.Text.Trim();
            _cfg.SourceLanguage = LangText(_sourceLang, "中文");
            _cfg.TargetLanguage = LangText(_targetLang, "English");
            _cfg.MaxConcurrency = (int)_concurrency.Value;
            _cfg.BatchSize = (int)_batchSize.Value;
            _cfg.LayerWhitelist = _layerWhite.Text.Trim();
            _cfg.LayerBlacklist = _layerBlack.Text.Trim();
            _cfg.BlockWhitelist = _blockWhite.Text.Trim();
            _cfg.SkipRegex = _skipRegex.Text.Trim();
            _cfg.SkipNumericOnly = _chkSkipNum.Checked;
            _cfg.SkipSymbolOnly = _chkSkipSym.Checked;
            _cfg.TranslateText = _chkText.Checked;
            _cfg.TranslateMText = _chkMText.Checked;
            _cfg.TranslateDimension = _chkDim.Checked;
            _cfg.TranslateAttribute = _chkAttr.Checked;
            _cfg.TranslateTable = _chkTable.Checked;
            _cfg.TranslateTableHeader = _chkTableHeader.Checked;
            _cfg.ShowPreview = _chkPreview.Checked;
            _cfg.ZoomToModified = _chkZoom.Checked;
            _cfg.UseTranslationCache = _chkCache.Checked;
            _cfg.UseContextGrouping = _chkContextGroup.Checked;
            _cfg.GuardSpecTokens = _chkGuard.Checked;
            _cfg.UseGeomExtentsFit = _chkGeom.Checked;

            var enabledList = new List<string>();
            foreach (var kv in _termSetChecks) if (kv.Value.Checked) enabledList.Add(kv.Key);
            _cfg.EnabledTermSets = string.Join(";", enabledList);
            _cfg.ForceTermReplace = _chkForceTerm.Checked;

            _cfg.Save();

            // 术语表回写：以界面当前表格为准（编辑 + 新增）
            CommitTermEdits();
            _term.Load();
            foreach (var tr in _termAll)
            {
                if (string.IsNullOrWhiteSpace(tr.Source)) continue;
                _term.Add(tr.Source, tr.Target);
            }
            _term.Save();

            _dirty = false;
            if (invalid.Count > 0)
            {
                MessageBox.Show(string.Join("\n", invalid.ToArray()), "设置已保存（含提醒）",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return true;
        }

        /// <summary>恢复默认设置（只重置配置项，不动用户术语库）。</summary>
        private void RestoreDefaults()
        {
            var r = MessageBox.Show(
                "将把接口、过滤规则、翻译对象等设置恢复为出厂默认值。\n" +
                "DeepSeek API Key 与百度凭据会被清空，术语表不受影响。\n\n是否继续？",
                "恢复默认设置", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
            var def = new AppConfig();
            _loading = true;
            ApplyConfigToUi(def);
            _loading = false;
            _dirty = true;
        }

        // ==================== 未保存提醒 ====================

        private void WatchChanges(Control parent)
        {
            if (parent == null) return;
            if (ReferenceEquals(parent, _termSearch)) return; // 搜索框只是视图过滤，不算配置改动
            if (parent is TextBoxBase)
            {
                parent.TextChanged += MarkDirty;
            }
            else if (parent is ComboBox)
            {
                ((ComboBox)parent).SelectedIndexChanged += MarkDirty;
                ((ComboBox)parent).TextChanged += MarkDirty;
            }
            else if (parent is CheckBox)
            {
                ((CheckBox)parent).CheckedChanged += MarkDirty;
            }
            else if (parent is NumericUpDown)
            {
                ((NumericUpDown)parent).ValueChanged += MarkDirty;
            }
            else if (parent is DataGridView)
            {
                ((DataGridView)parent).CellValueChanged += (s, e) => MarkDirty(s, e);
            }
            foreach (Control child in parent.Controls) WatchChanges(child);
        }

        private void MarkDirty(object sender, EventArgs e)
        {
            if (_loading || _rebuilding) return;
            _dirty = true;
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (_loading || !_dirty) return;
            if (DialogResult == DialogResult.OK) return;
            var r = MessageBox.Show("有未保存的修改，是否保存后关闭？", "未保存的修改",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (r == DialogResult.Yes) SaveValues();
        }

        // ==================== 一键导出 / 导入配置包（行为与旧版一致）====================

        /// <summary>
        /// 把 配置 + 用户术语 + 翻译缓存 打包成 zip 配置包。
        /// 出于安全，百度 AppID/密钥 与 DeepSeek API Key 一律清空不随包外带。
        /// </summary>
        private void ExportConfigPackage()
        {
            using (var dlg = new SaveFileDialog { Filter = "配置包 (*.zip)|*.zip", FileName = "CadTranslatePlugin-config.zip" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var dir = AppConfig.ConfigDirectory;
                    if (!Directory.Exists(dir))
                    {
                        MessageBox.Show("本机还没有可导出的配置，请先保存一次设置。", "导出配置包",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    using (var fs = File.Create(dlg.FileName))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        AddZipEntryText(zip, "config.xml", SerializeConfig(SanitizedConfig()));
                        AddZipEntryFile(zip, "terminology.tsv", Path.Combine(dir, "terminology.tsv"));
                        AddZipEntryFile(zip, "translation_cache.tsv", Path.Combine(dir, "translation_cache.tsv"));
                    }
                    MessageBox.Show("已导出配置包：\n" + dlg.FileName +
                        "\n\n说明：百度 AppID/密钥 与 DeepSeek API Key 已清空（避免密钥随包外带），" +
                        "\n新电脑导入后请在“设置 → 接口”重新填写再保存。", "导出配置包",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("导出失败：" + ex.Message, "导出配置包",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        /// <summary>导出“完整迁移安装包”：插件本体(bundle) + 脱敏配置 + 术语/缓存 + install.cmd + 说明。</summary>
        private void ExportInstallPackage()
        {
            using (var dlg = new SaveFileDialog { Filter = "安装包 (*.zip)|*.zip", FileName = "CAD一键翻译插件-迁移安装包.zip" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    var srcBundle = Path.Combine(appData, "Autodesk", "ApplicationPlugins", "CadTranslatePlugin.bundle");
                    if (!File.Exists(Path.Combine(srcBundle, "PackageContents.xml")))
                    {
                        MessageBox.Show("未找到插件本体 bundle 文件夹，无法生成完整安装包。\n" +
                            "请确认本插件是通过 ApplicationPlugins 方式安装的（目录：" + srcBundle + "）。",
                            "导出迁移安装包", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }

                    var dllPath = Path.Combine(srcBundle, "Contents", "Windows", "CadTranslatePlugin.dll");
                    if (!File.Exists(dllPath)) dllPath = Path.Combine(srcBundle, "CadTranslatePlugin.dll");

                    using (var fs = File.Create(dlg.FileName))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        AddZipEntryFile(zip, "CadTranslatePlugin.bundle/PackageContents.xml",
                            Path.Combine(srcBundle, "PackageContents.xml"));
                        AddZipEntryFile(zip, "CadTranslatePlugin.bundle/Contents/Windows/CadTranslatePlugin.dll", dllPath);
                        AddZipEntryFile(zip, "CadTranslatePlugin.bundle/Contents/Windows/CadTranslatePlugin.pdb",
                            Path.Combine(srcBundle, "Contents", "Windows", "CadTranslatePlugin.pdb"));

                        AddZipEntryText(zip, "config.xml", SerializeConfig(SanitizedConfig()));
                        AddZipEntryFile(zip, "terminology.tsv", Path.Combine(AppConfig.ConfigDirectory, "terminology.tsv"));
                        AddZipEntryFile(zip, "translation_cache.tsv", Path.Combine(AppConfig.ConfigDirectory, "translation_cache.tsv"));

                        AddZipEntryTextEnc(zip, "install.cmd", BuildInstallCmd(), Encoding.GetEncoding("gb2312"));
                        AddZipEntryText(zip, "readme.txt", BuildReadme());
                    }

                    MessageBox.Show("已生成完整迁移安装包：\n" + dlg.FileName +
                        "\n\n新电脑解压后双击 install.cmd 即可自动安装（含插件本体，无需手动复制 bundle）。" +
                        "\n百度/DeepSeek 的 API 凭据已清空，安装后需在新电脑“设置 → 接口”重新填写。",
                        "导出迁移安装包", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("导出失败：" + ex.Message, "导出迁移安装包",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        /// <summary>生成 install.cmd（自动复制 bundle + 配置到正确位置）。</summary>
        private static string BuildInstallCmd()
        {
            return "@echo off\r\n" +
                   "setlocal\r\n" +
                   "echo ==============================================\r\n" +
                   "echo   CAD 一键翻译插件 - 一键安装（自动部署）\r\n" +
                   "echo ==============================================\r\n" +
                   "echo.\r\n" +
                   "REM ---- 1. 安装插件本体 Bundle（开机自启动）----\r\n" +
                   "set \"BUNDLE_DST=%APPDATA%\\Autodesk\\ApplicationPlugins\\CadTranslatePlugin.bundle\"\r\n" +
                   "if not exist \"%BUNDLE_DST%\" mkdir \"%BUNDLE_DST%\"\r\n" +
                   "if not exist \"%BUNDLE_DST%\\Contents\\Windows\" mkdir \"%BUNDLE_DST%\\Contents\\Windows\"\r\n" +
                   "copy /Y \"%~dp0CadTranslatePlugin.bundle\\PackageContents.xml\" \"%BUNDLE_DST%\\PackageContents.xml\" >nul\r\n" +
                   "copy /Y \"%~dp0CadTranslatePlugin.bundle\\Contents\\Windows\\CadTranslatePlugin.dll\" \"%BUNDLE_DST%\\Contents\\Windows\\CadTranslatePlugin.dll\" >nul\r\n" +
                   "copy /Y \"%~dp0CadTranslatePlugin.bundle\\Contents\\Windows\\CadTranslatePlugin.pdb\" \"%BUNDLE_DST%\\Contents\\Windows\\CadTranslatePlugin.pdb\" >nul\r\n" +
                   "REM ---- 2. 安装配置 / 术语库 / 缓存（凭据已清空，需重新填写）----\r\n" +
                   "set \"CFG_DST=%APPDATA%\\CadTranslatePlugin\"\r\n" +
                   "if not exist \"%CFG_DST%\" mkdir \"%CFG_DST%\"\r\n" +
                   "if exist \"%APPDATA%\\CadTranslatePlugin\\config.xml\" copy /Y \"%APPDATA%\\CadTranslatePlugin\\config.xml\" \"%APPDATA%\\CadTranslatePlugin\\config.bak.xml\" >nul\r\n" +
                   "if exist \"%~dp0config.xml\" copy /Y \"%~dp0config.xml\" \"%CFG_DST%\\config.xml\" >nul\r\n" +
                   "if exist \"%~dp0terminology.tsv\" copy /Y \"%~dp0terminology.tsv\" \"%CFG_DST%\\terminology.tsv\" >nul\r\n" +
                   "if exist \"%~dp0translation_cache.tsv\" copy /Y \"%~dp0translation_cache.tsv\" \"%CFG_DST%\\translation_cache.tsv\" >nul\r\n" +
                   "echo.\r\n" +
                   "echo 插件与配置已安装到本机！\r\n" +
                   "echo 接下来：\r\n" +
                   "echo   1) 启动 AutoCAD\r\n" +
                   "echo   2) 输入命令 CADTSETUP\r\n" +
                   "echo   3) 在“接口”页重新填写 百度 / DeepSeek 的 API 凭据，点“保存”\r\n" +
                   "echo   4) 输入 CADTR 开始翻译\r\n" +
                   "echo.\r\n" +
                   "pause\r\n";
        }

        /// <summary>生成 readme.txt 说明（UTF-8，带版本号）。</summary>
        private static string BuildReadme()
        {
            var ver = typeof(ConfigDialog).Assembly.GetName().Version == null ? "未知" : typeof(ConfigDialog).Assembly.GetName().Version.ToString();
            return "CAD 一键翻译插件 - 迁移安装包（v" + ver + "，AutoCAD 2022）\r\n" +
                   "==================================================\r\n" +
                   "\r\n" +
                   "【这是什么】\r\n" +
                   "一个“免手动复制”的一键安装包。包含插件本体(bundle)、配置、术语库、翻译缓存。\r\n" +
                   "\r\n" +
                   "【在新电脑上安装】\r\n" +
                   "1. 把本文件夹（或本文件夹打成的 zip）拷到新电脑任意位置（如桌面），解压。\r\n" +
                   "2. 双击 install.cmd，按提示运行（会自动把插件放到正确位置）。\r\n" +
                   "3. 启动 AutoCAD，输入 CADTSETUP。\r\n" +
                   "4. 在“接口”页重新填写 百度/DeepSeek 的 API 凭据，点“保存”。\r\n" +
                   "5. 输入 CADTR 开始翻译。\r\n" +
                   "\r\n" +
                   "【说明】\r\n" +
                   "- config.xml 已把 百度AppID/密钥、DeepSeek API Key 清空（安全考虑），新电脑需重新填写。\r\n" +
                   "- 插件针对 AutoCAD 2022 编译；若新电脑是其他版本（2018~2024），请按该版本重新编译后替换 DLL。\r\n" +
                   "- 双击 install.cmd 前请先关闭新电脑上正在运行的 AutoCAD，避免 DLL 被占用。\r\n";
        }

        /// <summary>从 zip 配置包导入配置/术语/缓存，并把界面刷新为导入后的值。</summary>
        private void ImportConfigPackage()
        {
            using (var dlg = new OpenFileDialog { Filter = "配置包 (*.zip)|*.zip" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var dir = AppConfig.ConfigDirectory;
                    Directory.CreateDirectory(dir);

                    var bak = Path.Combine(dir, "config.bak.xml");
                    if (File.Exists(AppConfig.ConfigFilePath))
                    {
                        File.Copy(AppConfig.ConfigFilePath, bak, true);
                    }

                    var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    { "config.xml", "terminology.tsv", "translation_cache.tsv" };
                    using (var zip = new ZipArchive(File.OpenRead(dlg.FileName), ZipArchiveMode.Read))
                    {
                        foreach (var e in zip.Entries)
                        {
                            var name = e.Name;
                            if (name.Length == 0 || !wanted.Contains(name)) continue;
                            var target = Path.Combine(dir, name);
                            using (var src = e.Open())
                            using (var dst = File.Create(target))
                            {
                                src.CopyTo(dst);
                            }
                        }
                    }

                    _cfg = AppConfig.Load();
                    _term.Load();
                    LoadValues();

                    MessageBox.Show("配置包导入完成。\n\n百度/DeepSeek 的 API 凭据已清空，" +
                        "请在“接口”页重新填写后点“保存”。\n（导入前原 config.xml 已备份为 config.bak.xml）",
                        "导入配置包", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("导入失败：" + ex.Message, "导入配置包",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        /// <summary>返回一份凭据已清空的配置副本（用于导出，不触碰本机真实配置）。</summary>
        private AppConfig SanitizedConfig()
        {
            var c = new AppConfig
            {
                BaseUrl = _cfg.BaseUrl,
                Model = _cfg.Model,
                UseThinking = _cfg.UseThinking,
                SourceLanguage = _cfg.SourceLanguage,
                TargetLanguage = _cfg.TargetLanguage,
                Temperature = _cfg.Temperature,
                MaxConcurrency = _cfg.MaxConcurrency,
                BatchSize = _cfg.BatchSize,
                MaxRetries = _cfg.MaxRetries,
                TimeoutSeconds = _cfg.TimeoutSeconds,
                TranslationEngine = _cfg.TranslationEngine,
                BaiduDomain = _cfg.BaiduDomain,
                SkipNumericOnly = _cfg.SkipNumericOnly,
                SkipSymbolOnly = _cfg.SkipSymbolOnly,
                LayerWhitelist = _cfg.LayerWhitelist,
                LayerBlacklist = _cfg.LayerBlacklist,
                BlockWhitelist = _cfg.BlockWhitelist,
                SkipRegex = _cfg.SkipRegex,
                TranslateText = _cfg.TranslateText,
                TranslateMText = _cfg.TranslateMText,
                TranslateDimension = _cfg.TranslateDimension,
                TranslateAttribute = _cfg.TranslateAttribute,
                TranslateTable = _cfg.TranslateTable,
                TranslateTableHeader = _cfg.TranslateTableHeader,
                ShowPreview = _cfg.ShowPreview,
                ZoomToModified = _cfg.ZoomToModified,
                AutoFitLayout = _cfg.AutoFitLayout,
                CompactTranslation = _cfg.CompactTranslation,
                FitMaxShrink = _cfg.FitMaxShrink,
                FitMinHeightRatio = _cfg.FitMinHeightRatio,
                UseFontMapping = _cfg.UseFontMapping,
                FontMapping = _cfg.FontMapping,
                GuardSpecTokens = _cfg.GuardSpecTokens,
                UseTranslationCache = _cfg.UseTranslationCache,
                UseGeomExtentsFit = _cfg.UseGeomExtentsFit,
                ChunkSize = _cfg.ChunkSize,
                MaxRequestsPerSecond = _cfg.MaxRequestsPerSecond,
                MinRequestIntervalMs = _cfg.MinRequestIntervalMs,
                UseContextGrouping = _cfg.UseContextGrouping,
                EnabledTermSets = _cfg.EnabledTermSets,
                ForceTermReplace = _cfg.ForceTermReplace
                // ApiKey / BaiduAppId / BaiduSecretKey 刻意保持空
            };
            return c;
        }

        /// <summary>把一个 AppConfig 序列化为 XML 字符串（UTF-8，无 BOM）。</summary>
        private static string SerializeConfig(AppConfig cfg)
        {
            var ser = new XmlSerializer(typeof(AppConfig));
            var sb = new StringBuilder();
            using (var sw = new StringWriterUtf8(sb))
            {
                ser.Serialize(sw, cfg);
            }
            return sb.ToString();
        }

        private sealed class StringWriterUtf8 : StringWriter
        {
            public StringWriterUtf8(StringBuilder sb) : base(sb) { }
            public override Encoding Encoding { get { return new UTF8Encoding(false); } }
        }

        private static void AddZipEntryText(ZipArchive zip, string name, string content)
        {
            AddZipEntryTextEnc(zip, name, content, new UTF8Encoding(false));
        }

        private static void AddZipEntryTextEnc(ZipArchive zip, string name, string content, Encoding enc)
        {
            var e = zip.CreateEntry(name);
            using (var s = e.Open())
            using (var w = new StreamWriter(s, enc))
            {
                w.Write(content);
            }
        }

        private static void AddZipEntryFile(ZipArchive zip, string name, string path)
        {
            if (!File.Exists(path)) return;
            var e = zip.CreateEntry(name);
            using (var s = e.Open())
            using (var src = File.OpenRead(path))
            {
                src.CopyTo(s);
            }
        }

        private static string Cut(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }
    }
}
