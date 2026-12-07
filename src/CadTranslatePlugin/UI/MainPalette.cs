using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using CadTranslatePlugin.Config;
using CadTranslatePlugin.Models;
using CadTranslatePlugin.Translation;

namespace CadTranslatePlugin.UI
{
    /// <summary>
    /// 主控制面板（PaletteSet）。
    /// 界面结构：顶部状态条（引擎/语种/凭据/术语）→ 主操作（开始翻译）→ 次操作（翻译选中对象）
    /// → 更多操作（取消/撤销/补翻/学习，可折叠）→ 确定型进度 → 分级日志。
    /// 翻译逻辑保持不变：提取/预览/回写在主线程，仅大模型网络请求在后台线程。
    /// </summary>
    public sealed class MainPalette
    {
        private Autodesk.AutoCAD.Windows.PaletteSet _palette;
        private AppConfig _config;
        private Terminology _terminology;

        private UserControl _host;
        private Label _lblTitle;
        private Label _lblMeta;
        private Button _btnConfig;
        private Button _btnTranslate;
        private Button _btnSelection;
        private Button _btnMoreToggle;
        private TableLayoutPanel _morePanel;
        private CheckBox _chkZoom;
        private Label _lblProgress;
        private ProgressBar _progress;
        private Label _status;
        private RichTextBox _log;
        private TableLayoutPanel _logBar;
        private Button _btnCancel;
        private Button _btnUndo;
        private Button _btnRetry;
        private Button _btnLearn;
        private ToolTip _tip;
        private System.Windows.Forms.Timer _tick;

        private CancellationTokenSource _cts;
        private bool _isRunning;
        private bool _moreExpanded;
        private List<TranslateItem> _lastItems;
        private int _totalItems;
        private int _batchDone;
        private int _batchTotal;
        private DateTime _runStart;

        public MainPalette()
        {
            _config = AppConfig.Load();
            _terminology = new Terminology();
            _terminology.Load();
        }

        /// <summary>显示主面板（不存在则创建）。</summary>
        public void Show()
        {
            if (_palette == null || _palette.IsDisposed)
            {
                _palette = new Autodesk.AutoCAD.Windows.PaletteSet("CAD 一键翻译", Guid.NewGuid());
                _palette.Style = Autodesk.AutoCAD.Windows.PaletteSetStyles.ShowAutoHideButton |
                                 Autodesk.AutoCAD.Windows.PaletteSetStyles.ShowCloseButton;
                _host = BuildControl();
                _palette.Add("主面板", _host);
                _palette.Dock = Autodesk.AutoCAD.Windows.DockSides.Left;
                _palette.MinimumSize = UiStyle.Sz(300, 460);
                try { _palette.Size = UiStyle.Sz(330, 640); }
                catch (Exception) { /* 部分版本 PaletteSet 尺寸由 AutoCAD 管理，忽略 */ }
            }
            _palette.Visible = true;
            RefreshHeader();
        }

        // ==================== 界面构建 ====================

        private UserControl BuildControl()
        {
            var host = new UserControl
            {
                Dock = DockStyle.Fill,
                AutoScaleDimensions = new SizeF(96F, 96F),
                AutoScaleMode = AutoScaleMode.None,
                Font = UiStyle.FontBase,
                BackColor = Color.White,
                Padding = new Padding(10, 8, 10, 8)
            };

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                BackColor = Color.White,
                Margin = new Padding(0)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(62)));  // 0 标题/状态
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));              // 1 分隔线
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(54)));  // 2 主操作
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(40)));  // 3 次操作
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(24)));  // 4 更多操作开关
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));                 // 5 更多操作区
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(28)));  // 6 选项
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(20)));  // 7 进度文字
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(14)));  // 8 进度条
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(22)));  // 9 状态
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(28)));  // 10 日志工具条
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));             // 11 日志

            _tip = new ToolTip { AutoPopDelay = 8000, InitialDelay = 300, ReshowDelay = 200 };

            // ---- 0 顶部状态条 ----
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Margin = new Padding(0, 0, 0, 4)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(56)));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(30)));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.S(22)));

            _lblTitle = new Label
            {
                Text = "CAD 一键翻译",
                Font = UiStyle.FontTitle,
                ForeColor = UiStyle.TextMain,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            header.Controls.Add(_lblTitle, 0, 0);

            _btnConfig = new Button { Text = "设置", Dock = DockStyle.Fill, Margin = new Padding(4, 4, 0, 4) };
            UiStyle.Link(_btnConfig);
            _btnConfig.Click += (s, e) => OpenConfig();
            header.Controls.Add(_btnConfig, 1, 0);

            _lblMeta = new Label
            {
                Text = "正在读取配置…",
                Font = UiStyle.FontSmall,
                ForeColor = UiStyle.TextMuted,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            header.SetColumnSpan(_lblMeta, 2);
            header.Controls.Add(_lblMeta, 0, 1);
            root.Controls.Add(header, 0, 0);

            // ---- 1 分隔线 ----
            root.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = UiStyle.Border, Margin = new Padding(0) }, 0, 1);

            // ---- 2 主操作 ----
            _btnTranslate = new Button
            {
                Text = "开始翻译（全图）",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 8, 0, 6),
                Height = 40
            };
            UiStyle.Primary(_btnTranslate);
            _btnTranslate.Click += (s, e) => RunTranslate(false);
            root.Controls.Add(_btnTranslate, 0, 2);

            // ---- 3 次操作 ----
            _btnSelection = new Button
            {
                Text = "翻译选中对象",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 4)
            };
            UiStyle.Secondary(_btnSelection);
            _btnSelection.Click += (s, e) => RunTranslate(true);
            root.Controls.Add(_btnSelection, 0, 3);

            // ---- 4 更多操作开关 ----
            _btnMoreToggle = new Button
            {
                Text = "更多操作 ▾",
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                TextAlign = ContentAlignment.MiddleLeft,
                Font = UiStyle.FontSmall
            };
            UiStyle.Link(_btnMoreToggle);
            _btnMoreToggle.Click += (s, e) => SetMoreExpanded(!_moreExpanded);
            root.Controls.Add(_btnMoreToggle, 0, 4);

            // ---- 5 更多操作区（2×2）----
            _morePanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 2, 0, 2),
                Visible = false
            };
            _morePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _morePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

            _btnCancel = new Button { Text = "取消翻译", Dock = DockStyle.Fill, Enabled = false, Margin = new Padding(0, 0, 3, 3) };
            _btnCancel.Click += (s, e) => CancelTranslate();
            _btnUndo = new Button { Text = "撤销上次翻译", Dock = DockStyle.Fill, Enabled = false, Margin = new Padding(0, 0, 0, 3) };
            _btnUndo.Click += (s, e) => RunUndo();
            _btnRetry = new Button { Text = "补翻失败项", Dock = DockStyle.Fill, Enabled = false, Margin = new Padding(0, 0, 3, 0) };
            _btnRetry.Click += (s, e) => RunRetry();
            _btnLearn = new Button { Text = "学习修正译文", Dock = DockStyle.Fill, Enabled = false, Margin = new Padding(0) };
            _btnLearn.Click += (s, e) => RunLearn();
            foreach (var b in new[] { _btnCancel, _btnUndo, _btnRetry, _btnLearn })
            {
                b.Height = UiStyle.S(30);
                UiStyle.Secondary(b);
            }
            _morePanel.Controls.Add(_btnCancel, 0, 0);
            _morePanel.Controls.Add(_btnUndo, 1, 0);
            _morePanel.Controls.Add(_btnRetry, 0, 1);
            _morePanel.Controls.Add(_btnLearn, 1, 1);
            root.Controls.Add(_morePanel, 0, 5);

            // ---- 6 选项 ----
            _chkZoom = new CheckBox
            {
                Text = "翻译后缩放到修改对象",
                Checked = _config.ZoomToModified,
                Dock = DockStyle.Fill,
                AutoSize = false,
                Font = UiStyle.FontSmall,
                ForeColor = UiStyle.TextMain
            };
            _chkZoom.CheckedChanged += (s, e) => { _config.ZoomToModified = _chkZoom.Checked; _config.Save(); };
            root.Controls.Add(_chkZoom, 0, 6);

            // ---- 7/8 进度 ----
            _lblProgress = new Label
            {
                Text = "就绪",
                Dock = DockStyle.Fill,
                Font = UiStyle.FontSmall,
                ForeColor = UiStyle.TextMuted,
                TextAlign = ContentAlignment.MiddleLeft
            };
            root.Controls.Add(_lblProgress, 0, 7);

            _progress = new ProgressBar
            {
                Dock = DockStyle.Fill,
                Style = ProgressBarStyle.Continuous,
                Maximum = 100,
                Margin = new Padding(0, 0, 0, 2)
            };
            root.Controls.Add(_progress, 0, 8);

            // ---- 9 状态 ----
            _status = new Label
            {
                Text = "就绪",
                Dock = DockStyle.Fill,
                Font = UiStyle.FontSmall,
                ForeColor = UiStyle.TextMain,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            root.Controls.Add(_status, 0, 9);

            // ---- 10 日志工具条 ----
            _logBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 5,
                RowCount = 1,
                Margin = new Padding(0, 4, 0, 2)
            };
            _logBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _logBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(44)));
            _logBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(44)));
            _logBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(44)));
            _logBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(44)));

            var lblLog = new Label
            {
                Text = "运行日志",
                Dock = DockStyle.Fill,
                Font = UiStyle.FontSmall,
                ForeColor = UiStyle.TextMuted,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _logBar.Controls.Add(lblLog, 0, 0);

            var btnClear = new Button { Text = "清空", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(2, 0, 0, 0) };
            UiStyle.Link(btnClear);
            btnClear.Click += (s, e) => { if (_log != null) _log.Clear(); };
            _logBar.Controls.Add(btnClear, 1, 0);

            var btnCopy = new Button { Text = "复制", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(2, 0, 0, 0) };
            UiStyle.Link(btnCopy);
            btnCopy.Click += (s, e) => CopyLog();
            _logBar.Controls.Add(btnCopy, 2, 0);

            var btnExportLog = new Button { Text = "导出", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(2, 0, 0, 0) };
            UiStyle.Link(btnExportLog);
            btnExportLog.Click += (s, e) => ExportLog();
            _logBar.Controls.Add(btnExportLog, 3, 0);

            // v1.19：一键诊断包（环境信息 + 脱敏配置 + 最近日志）
            var btnDiag = new Button { Text = "诊断", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(2, 0, 0, 0) };
            UiStyle.Link(btnDiag);
            btnDiag.Click += (s, e) => ExportDiagnosticPack();
            _logBar.Controls.Add(btnDiag, 4, 0);
            root.Controls.Add(_logBar, 0, 10);

            // ---- 11 日志 ----
            _log = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(252, 252, 253),
                ForeColor = UiStyle.TextMain,
                Font = UiStyle.FontMono,
                DetectUrls = false,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                Margin = new Padding(0)
            };
            root.Controls.Add(_log, 0, 11);

            host.Controls.Add(root);

            _tick = new System.Windows.Forms.Timer { Interval = 1000 };
            _tick.Tick += (s, e) => UpdateProgressText();

            AttachShortcut(host);

            RefreshHeader();
            SetRunning(false);
            AppendLog("面板已就绪。按 Ctrl+Enter 可快速开始全图翻译。", UiStyle.TextMuted);
            return host;
        }

        // ==================== 顶部状态条 ====================

        /// <summary>刷新引擎 / 语种 / 凭据 / 术语条数等状态信息。</summary>
        private void RefreshHeader()
        {
            if (_lblMeta == null) return;
            var keyOk = IsBaiduEngine()
                ? (!string.IsNullOrWhiteSpace(_config.BaiduAppId) && !string.IsNullOrWhiteSpace(_config.BaiduSecretKey))
                : !string.IsNullOrEmpty(_config.ApiKey);

            var termCount = 0;
            try
            {
                foreach (var set in _terminology.Sets)
                {
                    if (set.Builtin && !IsTermSetEnabled(set.Key)) continue;
                    termCount += set.Count;
                }
            }
            catch (Exception)
            {
                // 术语库读取异常不影响状态展示
            }

            var keyText = keyOk ? (IsBaiduEngine() ? "百度凭据已配置" : "API Key 已配置")
                                : (IsBaiduEngine() ? "百度凭据未配置" : "API Key 未配置");
            _lblMeta.Text = string.Format("{0} · {1} → {2} · {3} · 术语 {4} 条",
                EngineName(), _config.SourceLanguage, _config.TargetLanguage, keyText, termCount);
            _lblMeta.ForeColor = keyOk ? UiStyle.TextMuted : UiStyle.Err;

            if (_tip != null)
            {
                _tip.SetToolTip(_btnTranslate, keyOk
                    ? "快捷键 Ctrl+Enter"
                    : "缺少翻译凭据：请点右上角“设置”填写后再翻译");
            }
        }

        private bool IsTermSetEnabled(string key)
        {
            var raw = _config.EnabledTermSets ?? string.Empty;
            foreach (var part in raw.Split(new[] { ';', '；', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(part.Trim(), key, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // ==================== 更多操作 ====================

        private void SetMoreExpanded(bool expanded)
        {
            _moreExpanded = expanded;
            if (_morePanel != null) _morePanel.Visible = expanded;
            if (_btnMoreToggle != null) _btnMoreToggle.Text = expanded ? "更多操作 ▴" : "更多操作 ▾";
        }

        // ==================== 快捷键 ====================

        private void AttachShortcut(Control parent)
        {
            if (parent == null) return;
            parent.KeyDown += OnShortcutKeyDown;
            foreach (Control child in parent.Controls) AttachShortcut(child);
        }

        private void OnShortcutKeyDown(object sender, KeyEventArgs e)
        {
            if (!e.Control || (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Return)) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            if (_btnTranslate != null && _btnTranslate.Enabled) RunTranslate(false);
        }

        // ==================== 日志 ====================

        private void AppendLog(string msg)
        {
            AppendLog(msg, ClassifyLog(msg));
        }

        private void AppendLog(string msg, Color color)
        {
            if (_log == null || _log.IsDisposed) return;
            if (_log.TextLength > 200000) _log.Clear();
            // v1.19：同步落盘（%APPDATA%\CadTranslatePlugin\logs\plugin-yyyyMMdd.log），供售后排查
            Diagnostics.Logger.Write(msg);
            _log.SelectionStart = _log.TextLength;
            _log.SelectionLength = 0;
            _log.SelectionColor = UiStyle.TextMuted;
            _log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  ");
            _log.SelectionColor = color;
            _log.AppendText(msg + Environment.NewLine);
            _log.SelectionColor = UiStyle.TextMain;
            _log.ScrollToCaret();
        }

        /// <summary>按关键字给日志分级着色（成功=绿、失败=红、阶段=蓝、其余=灰）。</summary>
        private static Color ClassifyLog(string msg)
        {
            var m = msg ?? string.Empty;
            if (m.IndexOf("失败", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("出错", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("错误", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("无效", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("缺少", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("未配置", StringComparison.Ordinal) >= 0)
                return UiStyle.Err;
            if (m.IndexOf("完成", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("成功", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("已学习", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("已撤销", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("已还原", StringComparison.Ordinal) >= 0)
                return UiStyle.Ok;
            if (m.IndexOf("开始", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("正在", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("提取到", StringComparison.Ordinal) >= 0 ||
                m.IndexOf("调用", StringComparison.Ordinal) >= 0)
                return UiStyle.Accent;
            return UiStyle.TextMuted;
        }

        private void CopyLog()
        {
            if (_log == null || string.IsNullOrEmpty(_log.Text)) return;
            try { Clipboard.SetText(_log.Text); _status.Text = "日志已复制到剪贴板"; }
            catch (Exception ex) { _status.Text = "复制失败：" + ex.Message; }
        }

        private void ExportLog()
        {
            if (_log == null || string.IsNullOrEmpty(_log.Text)) return;
            using (var dlg = new SaveFileDialog
            {
                Filter = "文本文件 (*.txt)|*.txt",
                FileName = "CAD翻译日志_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".txt"
            })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try
                {
                    System.IO.File.WriteAllText(dlg.FileName, _log.Text, new System.Text.UTF8Encoding(true));
                    _status.Text = "日志已导出：" + dlg.FileName;
                }
                catch (Exception ex)
                {
                    _status.Text = "导出失败：" + ex.Message;
                }
            }
        }

        /// <summary>一键诊断包（v1.19）：桌面生成 zip，含环境信息 / 脱敏配置 / 最近日志。</summary>
        private void ExportDiagnosticPack()
        {
            try
            {
                var zip = Diagnostics.DiagnosticPack.Create();
                AppendLog("诊断包已生成：" + zip, UiStyle.Ok);
                _status.Text = "诊断包已生成于桌面";
            }
            catch (Exception ex)
            {
                AppendLog("生成诊断包失败：" + ex.Message, UiStyle.Err);
                _status.Text = "诊断包生成失败";
            }
        }

        // ==================== 设置 ====================

        private void OpenConfig()
        {
            using (var dlg = new ConfigDialog(_config, _terminology))
            {
                dlg.ShowDialog(GetMainWindowHandle());
            }
            // 配置包导入会替换配置文件，统一从磁盘重载，避免界面与运行态不一致
            _config = AppConfig.Load();
            _terminology = new Terminology();
            _terminology.Load();
            if (_chkZoom != null) _chkZoom.Checked = _config.ZoomToModified;
            RefreshHeader();
        }

        private static System.Windows.Forms.IWin32Window GetMainWindowHandle()
        {
            var h = AcApp.MainWindow.Handle;
            return h == IntPtr.Zero ? null : new Win32Window(h);
        }

        private sealed class Win32Window : System.Windows.Forms.IWin32Window
        {
            private readonly IntPtr _h;
            public Win32Window(IntPtr h) { _h = h; }
            public IntPtr Handle { get { return _h; } }
        }

        /// <summary>仅弹出配置对话框（供 CADTSETUP 命令使用）。</summary>
        public void ShowSetupOnly()
        {
            OpenConfig();
        }

        // ==================== 翻译执行 ====================

        private void RunTranslate(bool useSelection)
        {
            if (_isRunning)
            {
                AppendLog("翻译正在进行中，请先取消或等待完成。", UiStyle.Warn);
                return;
            }
            if (!Plugin.RequireLicense())
            {
                AppendLog("未激活且试用已到期，翻译被暂停。请完成授权激活。", UiStyle.Err);
                return;
            }
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            if (!EnsureEngineConfigured()) return;

            SetRunning(true);
            _totalItems = 0;
            _batchDone = 0;
            _batchTotal = 0;
            _runStart = DateTime.Now;
            _progress.Style = ProgressBarStyle.Marquee;
            _lblProgress.Text = "正在提取图纸文本…";
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            AppendLog(useSelection ? "开始翻译选中对象…" : "开始翻译全图…");

            var orchestrator = new TranslateOrchestrator(_config, _terminology);
            var progress = new Progress<string>(msg => HandleProgress(msg));

            try
            {
                // 阶段一：提取（主线程）
                var items = orchestrator.Extract(useSelection, token, out var extractCancel);
                if (extractCancel || token.IsCancellationRequested)
                {
                    SetRunning(false);
                    _status.Text = "已取消";
                    AppendLog("操作已取消。", UiStyle.Warn);
                    return;
                }
                orchestrator.CurrentItems = items;
                if (!string.IsNullOrEmpty(orchestrator.LastScanSummary))
                    AppendLog(orchestrator.LastScanSummary);
                AppendLog(string.Format("提取到 {0} 项文本。", items.Count));
                if (orchestrator.LastIncrementalCount > 0)
                    AppendLog(string.Format("增量翻译：跳过 {0} 条（本次已译过，不再请求 API）。如需全部重翻，可在 config.xml 中把 RetranslateExisting 设为 true。",
                        orchestrator.LastIncrementalCount), UiStyle.Ok);
                if (items.Count == 0)
                {
                    _status.Text = "没有可翻译的文本";
                    AppendLog("当前图纸没有符合翻译条件的文本。请检查：翻译对象开关是否全关、图层黑白名单与跳过正则是否把文字全部排除、文字是否位于动态块或外部参照内部（这两类不在处理范围）。", UiStyle.Warn);
                    SetRunning(false);
                    return;
                }

                // 阶段二：翻译范围确认（主线程）
                var toTranslate = new List<TranslateItem>();
                foreach (var it in items) if (!it.Skipped) toTranslate.Add(it);
                if (toTranslate.Count == 0)
                {
                    _status.Text = "没有可翻译的文本";
                    SetRunning(false);
                    return;
                }

                if (_config.ShowPreview)
                {
                    using (var pd = new PreviewDialog(toTranslate))
                    {
                        var r = pd.ShowDialog(GetMainWindowHandle());
                        if (r != DialogResult.OK)
                        {
                            SetRunning(false);
                            _status.Text = "已取消";
                            AppendLog("已在翻译范围确认中取消。", UiStyle.Warn);
                            return;
                        }
                        pd.ApplySelections();
                    }
                    toTranslate.Clear();
                    foreach (var it in items) if (!it.Skipped) toTranslate.Add(it);
                    if (toTranslate.Count == 0)
                    {
                        SetRunning(false);
                        _status.Text = "未选择任何项";
                        AppendLog("没有勾选任何待翻译项。", UiStyle.Warn);
                        return;
                    }
                }

                // 阶段三：翻译（后台线程）
                var snapshot = new List<TranslateItem>(toTranslate);
                _totalItems = snapshot.Count;
                AppendLog(string.Format("正在调用 {0} 翻译 {1} 条文本…", EngineName(), snapshot.Count));
                _lblProgress.Text = string.Format("共 {0} 条 · 已用 0 秒", snapshot.Count);

                Task.Run(() =>
                {
                    try
                    {
                        var result = orchestrator.TranslateAsync(snapshot, token, progress);

                        BeginInvokeOnUi(() =>
                        {
                            try
                            {
                                var written = orchestrator.WriteBack(snapshot, token, progress);
                                _lastItems = snapshot;
                                if (token.IsCancellationRequested)
                                {
                                    _status.Text = string.Format("已取消（已写回 {0} 条）", written);
                                    AppendLog(string.Format("已取消。已写回 {0} 条。", written), UiStyle.Warn);
                                }
                                else
                                {
                                    _status.Text = string.Format("成功 {0} / 失败 {1}", result.Succeeded, result.Failed);
                                    AppendLog(string.Format("翻译完成：成功 {0}，失败 {1}，写回 {2} 条。",
                                        result.Succeeded, result.Failed, written),
                                        result.Failed > 0 ? UiStyle.Warn : UiStyle.Ok);
                                    LogFailureDetails(snapshot);
                                    if (_config.ZoomToModified && written > 0) ZoomToModifiedItems(doc);
                                }
                            }
                            catch (Exception ex)
                            {
                                _status.Text = "回写出错";
                                AppendLog("回写出错：" + ex.Message, UiStyle.Err);
                            }
                            finally
                            {
                                SetRunning(false);
                                if (!token.IsCancellationRequested) _progress.Value = 100;
                            }
                        });
                    }
                    catch (OperationCanceledException)
                    {
                        BeginInvokeOnUi(() =>
                        {
                            _status.Text = "已取消";
                            AppendLog("翻译已取消。", UiStyle.Warn);
                            SetRunning(false);
                        });
                    }
                    catch (Exception ex)
                    {
                        BeginInvokeOnUi(() =>
                        {
                            _status.Text = "翻译出错";
                            AppendLog("翻译出错：" + ex.Message, UiStyle.Err);
                            SetRunning(false);
                        });
                    }
                });
            }
            catch (Exception ex)
            {
                _status.Text = "出错";
                AppendLog("错误：" + ex.Message, UiStyle.Err);
                SetRunning(false);
            }
        }

        /// <summary>
        /// 统一处理引擎进度回调：写状态与日志，并从“批次 x/y / 分组 x/y”解析出确定型进度。
        /// 解析不到具体批次时保持不确定进度（跑马灯），避免伪造进度。
        /// </summary>
        private void HandleProgress(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            _status.Text = msg;
            AppendLog(msg);
            var m = Regex.Match(msg, @"(\d+)\s*/\s*(\d+)");
            if (m.Success)
            {
                var done = 0;
                var total = 0;
                int.TryParse(m.Groups[1].Value, out done);
                int.TryParse(m.Groups[2].Value, out total);
                if (total > 0 && done >= 0 && done <= total)
                {
                    _batchDone = done;
                    _batchTotal = total;
                    _progress.Style = ProgressBarStyle.Continuous;
                    try { _progress.Value = Math.Max(0, Math.Min(100, done * 100 / total)); }
                    catch (ArgumentException) { /* 值越界忽略 */ }
                    UpdateProgressText();
                }
            }
        }

        /// <summary>按批次与耗时刷新进度文字（每秒一次）。</summary>
        private void UpdateProgressText()
        {
            if (_lblProgress == null) return;
            if (!_isRunning)
            {
                return;
            }
            var sec = (int)(DateTime.Now - _runStart).TotalSeconds;
            if (_batchTotal > 0)
            {
                var ratio = (double)_batchDone / _batchTotal;
                var eta = ratio > 0.02 ? (int)(sec * (1 - ratio) / ratio) : 0;
                _lblProgress.Text = string.Format("批次 {0}/{1} · {2} 条 · 已用 {3} 秒{4}",
                    _batchDone, _batchTotal, _totalItems, sec,
                    eta > 0 ? string.Format(" · 剩余约 {0} 秒", eta) : string.Empty);
            }
            else
            {
                _lblProgress.Text = string.Format("共 {0} 条 · 正在翻译 · 已用 {1} 秒", _totalItems, sec);
            }
        }

        /// <summary>当前是否使用百度翻译引擎。</summary>
        private bool IsBaiduEngine()
        {
            return string.Equals(_config.TranslationEngine, "Baidu", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>翻译引擎的显示名称。</summary>
        private string EngineName()
        {
            return IsBaiduEngine() ? "百度翻译" : "DeepSeek";
        }

        /// <summary>按所选引擎校验必要凭据，缺失时提示并打开设置。</summary>
        private bool EnsureEngineConfigured()
        {
            if (IsBaiduEngine())
            {
                if (string.IsNullOrWhiteSpace(_config.BaiduAppId) || string.IsNullOrWhiteSpace(_config.BaiduSecretKey))
                {
                    AppendLog("请先在“设置 → 接口”中填写百度 AppID 与密钥。", UiStyle.Err);
                    _status.Text = "缺少百度配置";
                    OpenConfig();
                    return false;
                }
            }
            else
            {
                if (string.IsNullOrEmpty(_config.ApiKey))
                {
                    AppendLog("请先在“设置 → 接口”中填写 DeepSeek API Key。", UiStyle.Err);
                    _status.Text = "缺少 API Key";
                    OpenConfig();
                    return false;
                }
            }
            return true;
        }

        private void CancelTranslate()
        {
            if (_cts != null)
            {
                AppendLog("正在取消…", UiStyle.Warn);
                try { _cts.Cancel(); } catch (ObjectDisposedException) { /* 忽略 */ }
            }
        }

        /// <summary>撤销上一次翻译，把实体还原到翻译前状态。</summary>
        private void RunUndo()
        {
            if (_isRunning) { AppendLog("请先等待当前操作结束。", UiStyle.Warn); return; }
            var orchestrator = new TranslateOrchestrator(_config, _terminology);
            if (!orchestrator.HasRollbackHistory) { AppendLog("没有可撤销的翻译历史。", UiStyle.Warn); _btnUndo.Enabled = false; return; }
            SetRunning(true);
            AppendLog("正在撤销上一次翻译…");
            try
            {
                var n = orchestrator.RollbackLast(CancellationToken.None);
                _status.Text = string.Format("已撤销 {0} 条", n);
                AppendLog(string.Format("已还原 {0} 条翻译。", n), UiStyle.Ok);
                if (n > 0 && _config.ZoomToModified) ZoomToModifiedItems(AcApp.DocumentManager.MdiActiveDocument);
            }
            catch (Exception ex)
            {
                _status.Text = "撤销失败";
                AppendLog("撤销失败：" + ex.Message, UiStyle.Err);
            }
            finally
            {
                SetRunning(false);
                _btnUndo.Enabled = orchestrator.HasRollbackHistory;
            }
        }

        /// <summary>仅对上次翻译中失败/未成功的项重新翻译并回写。</summary>
        private void RunRetry()
        {
            if (_isRunning) { AppendLog("请先等待当前操作结束。", UiStyle.Warn); return; }
            if (!Plugin.RequireLicense()) { AppendLog("未激活且试用已到期，补翻被暂停。请完成授权激活。", UiStyle.Err); return; }
            if (_lastItems == null || _lastItems.Count == 0) { AppendLog("没有待补翻的失败项。", UiStyle.Warn); _btnRetry.Enabled = false; return; }
            var failed = TranslateOrchestrator.GetFailedItems(_lastItems);
            if (failed.Count == 0)
            {
                AppendLog("上次没有失败项。", UiStyle.Ok);
                _btnRetry.Enabled = false;
                return;
            }
            if (!EnsureEngineConfigured()) return;

            SetRunning(true);
            _totalItems = failed.Count;
            _batchDone = 0;
            _batchTotal = 0;
            _runStart = DateTime.Now;
            _progress.Style = ProgressBarStyle.Marquee;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var orchestrator = new TranslateOrchestrator(_config, _terminology);
            var snapshot = new List<TranslateItem>(failed);
            var progress = new Progress<string>(msg => HandleProgress(msg));
            AppendLog(string.Format("补翻失败项 {0} 条（{1}）…", snapshot.Count, EngineName()));

            Task.Run(() =>
            {
                try
                {
                    var result = orchestrator.TranslateAsync(snapshot, token, progress);
                    BeginInvokeOnUi(() =>
                    {
                        try
                        {
                            var written = orchestrator.WriteBack(snapshot, token, progress);
                            _status.Text = string.Format("补翻完成：成功 {0} / 失败 {1}，写回 {2} 条",
                                result.Succeeded, result.Failed, written);
                            AppendLog(string.Format("补翻完成：成功 {0}，失败 {1}，写回 {2} 条。",
                                result.Succeeded, result.Failed, written),
                                result.Failed > 0 ? UiStyle.Warn : UiStyle.Ok);
                            LogFailureDetails(snapshot);
                            if (token.IsCancellationRequested) AppendLog("补翻被取消。", UiStyle.Warn);
                        }
                        catch (Exception ex)
                        {
                            _status.Text = "补翻回写出错";
                            AppendLog("补翻回写出错：" + ex.Message, UiStyle.Err);
                        }
                        finally
                        {
                            SetRunning(false);
                            _btnRetry.Enabled = TranslateOrchestrator.GetFailedItems(snapshot).Count > 0;
                            if (!token.IsCancellationRequested) _progress.Value = 100;
                        }
                    });
                }
                catch (Exception ex)
                {
                    BeginInvokeOnUi(() =>
                    {
                        _status.Text = "补翻出错";
                        AppendLog("补翻出错：" + ex.Message, UiStyle.Err);
                        SetRunning(false);
                        _btnRetry.Enabled = true;
                    });
                }
            });
        }

        /// <summary>打开人工修正对话框，把修正译文学习进本地缓存。</summary>
        private void RunLearn()
        {
            if (_isRunning) { AppendLog("请先等待当前操作结束。", UiStyle.Warn); return; }
            if (_lastItems == null || _lastItems.Count == 0)
            {
                AppendLog("请先执行一次翻译，再学习修正。", UiStyle.Warn);
                _btnLearn.Enabled = false;
                return;
            }
            var orchestrator = new TranslateOrchestrator(_config, _terminology);
            using (var dlg = new CorrectionDialog(_lastItems, orchestrator))
            {
                if (dlg.ShowDialog(GetMainWindowHandle()) != DialogResult.OK) return;
                dlg.LearnCorrections();
                var n = dlg.LearnedCount;
                if (n > 0)
                {
                    _status.Text = string.Format("已学习 {0} 条修正", n);
                    AppendLog(string.Format("已学习 {0} 条人工修正到缓存，下次遇到相同原文将直接复用。", n), UiStyle.Ok);
                }
                else
                {
                    AppendLog("没有检测到需要学习的修正（需在“修正译文”列填写并保存）。", UiStyle.Warn);
                }
            }
        }

        /// <summary>把委托封送到 UI 线程执行（从后台线程安全调用 AutoCAD UI）。</summary>
        private void BeginInvokeOnUi(Action action)
        {
            if (_log == null || _log.IsDisposed) { action(); return; }
            try
            {
                _log.BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                action();
            }
        }

        private void ZoomToModifiedItems(Autodesk.AutoCAD.ApplicationServices.Document doc)
        {
            try
            {
                doc.Editor.Regen();
            }
            catch (Exception)
            {
                // 忽略缩放失败
            }
        }

        private void SetRunning(bool running)
        {
            _isRunning = running;
            if (_btnTranslate != null) _btnTranslate.Enabled = !running;
            if (_btnSelection != null) _btnSelection.Enabled = !running;
            if (_btnCancel != null) _btnCancel.Enabled = running;
            if (_btnUndo != null) _btnUndo.Enabled = !running && Writer.TranslationHistory.Instance.HasHistory;
            if (_btnRetry != null) _btnRetry.Enabled = !running && _lastItems != null &&
                TranslateOrchestrator.GetFailedItems(_lastItems).Count > 0;
            if (_btnLearn != null) _btnLearn.Enabled = !running && _lastItems != null && _lastItems.Count > 0;

            if (running)
            {
                SetMoreExpanded(true); // 运行中自动展开，保证“取消”始终可见
            }
            else
            {
                if (_progress != null)
                {
                    _progress.Style = ProgressBarStyle.Continuous;
                    _progress.Value = 0;
                }
                if (_lblProgress != null) _lblProgress.Text = "就绪";
                if (_tick != null) _tick.Stop();
            }
            if (running && _tick != null) _tick.Start();
        }

        /// <summary>把翻译失败项的具体错误打印到日志，便于定位。</summary>
        private void LogFailureDetails(IList<TranslateItem> items)
        {
            if (items == null) return;
            var shown = 0;
            foreach (var it in items)
            {
                if (it.Succeeded || string.IsNullOrWhiteSpace(it.ErrorMessage)) continue;
                if (shown >= 8) { AppendLog("…其余失败项请使用“补翻失败项”重试。", UiStyle.TextMuted); break; }
                var src = it.OriginalText;
                if (src != null && src.Length > 50) src = src.Substring(0, 50) + "…";
                AppendLog(string.Format("  失败项「{0}」→ {1}", src, it.ErrorMessage), UiStyle.Err);
                shown++;
            }
        }
    }
}
