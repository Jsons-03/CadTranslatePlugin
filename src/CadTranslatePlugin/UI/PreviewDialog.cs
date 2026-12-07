using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using CadTranslatePlugin.Models;

namespace CadTranslatePlugin.UI
{
    /// <summary>
    /// 「翻译范围确认」对话框（原“翻译预览”）：回写前用表格确认哪些文本要翻译。
    /// 支持全选/反选、类型筛选、关键字搜索与勾选统计；未勾选项保持原文不动。
    /// </summary>
    public sealed class PreviewDialog : Form
    {
        private readonly List<TranslateItem> _items;
        private readonly HashSet<TranslateItem> _checked = new HashSet<TranslateItem>();
        private DataGridView _grid;
        private CheckBox _chkAll;
        private ComboBox _cmbKind;
        private TextBox _search;
        private Label _lblCount;
        private Button _btnOk;
        private bool _rebuilding;

        public PreviewDialog(List<TranslateItem> items)
        {
            _items = items == null ? new List<TranslateItem>() : items;
            foreach (var it in _items) _checked.Add(it);
            BuildUi();
            RebuildGrid();
        }

        private void BuildUi()
        {
            Text = "翻译范围确认";
            UiStyle.InitForm(this);
            StartPosition = FormStartPosition.CenterScreen;
            Size = UiStyle.Sz(820, 580);
            MinimumSize = UiStyle.Sz(640, 420);
            MinimizeBox = false;
            MaximizeBox = true;

            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = UiStyle.S(40),
                ColumnCount = 6,
                Padding = new Padding(10, 6, 10, 0),
                BackColor = Color.White
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(90)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(76)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(150)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(210)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));

            _chkAll = new CheckBox { Text = "全选当前", AutoSize = true, Dock = DockStyle.Fill, Checked = true };
            _chkAll.CheckedChanged += (s, e) => SetAllVisible(_chkAll.Checked);
            bar.Controls.Add(_chkAll, 0, 0);

            var btnInvert = new Button { Text = "反选", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(0, 1, 6, 3) };
            UiStyle.Secondary(btnInvert);
            btnInvert.Click += (s, e) => InvertVisible();
            bar.Controls.Add(btnInvert, 1, 0);

            _cmbKind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 6, 4) };
            _cmbKind.Items.AddRange(new object[] { "全部类型", "文字", "多行文字", "尺寸", "属性", "表格" });
            _cmbKind.SelectedIndex = 0;
            _cmbKind.SelectedIndexChanged += (s, e) => RebuildGrid();
            bar.Controls.Add(_cmbKind, 2, 0);

            _search = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 6, 4) };
            _search.TextChanged += (s, e) => RebuildGrid();
            bar.Controls.Add(_search, 3, 0);

            _lblCount = new Label
            {
                Text = "勾选 0 / 共 0",
                Dock = DockStyle.Fill,
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                TextAlign = ContentAlignment.MiddleLeft
            };
            bar.Controls.Add(_lblCount, 4, 0);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };

            var colCheck = new DataGridViewCheckBoxColumn
            {
                HeaderText = string.Empty,
                Width = UiStyle.S(34),
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            var colKind = new DataGridViewTextBoxColumn
            {
                HeaderText = "类型",
                Width = UiStyle.S(76),
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            var colText = new DataGridViewTextBoxColumn
            {
                HeaderText = "原文",
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = 100,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            var colLen = new DataGridViewTextBoxColumn
            {
                HeaderText = "字符数",
                Width = UiStyle.S(62),
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            _grid.Columns.AddRange(new DataGridViewColumn[] { colCheck, colKind, colText, colLen });
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellValueChanged += OnCellValueChanged;

            var tip = new Label
            {
                Text = "勾选项会被翻译并写回；取消勾选的项目保持原文不变。筛选/搜索只影响显示，不影响已勾选状态。",
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = UiStyle.S(26),
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                Padding = new Padding(12, 6, 6, 0)
            };

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 0) };
            body.Controls.Add(_grid);
            body.Controls.Add(tip);

            var bottom = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = UiStyle.S(52),
                ColumnCount = 2,
                Padding = new Padding(10, 6, 10, 8),
                BackColor = Color.White
            };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(190)));

            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var btnCancel = new Button { Text = "取消", Width = UiStyle.S(88), DialogResult = DialogResult.Cancel, Margin = new Padding(6, 0, 0, 0) };
            UiStyle.Secondary(btnCancel);
            _btnOk = new Button { Text = "开始翻译", Width = UiStyle.S(96), DialogResult = DialogResult.OK, Margin = new Padding(6, 0, 0, 0) };
            UiStyle.Primary(_btnOk);
            flow.Controls.Add(btnCancel);
            flow.Controls.Add(_btnOk);
            bottom.Controls.Add(flow, 1, 0);

            Controls.Add(body);
            Controls.Add(bar);
            Controls.Add(bottom);
        }

        private void RebuildGrid()
        {
            if (_grid == null) return;
            _rebuilding = true;
            try
            {
                _grid.Rows.Clear();
                var keyword = _search == null ? string.Empty : _search.Text.Trim();
                var kindFilter = _cmbKind == null ? "全部类型" : (_cmbKind.SelectedItem == null ? "全部类型" : _cmbKind.SelectedItem.ToString());

                foreach (var it in _items)
                {
                    if (kindFilter != "全部类型" && KindLabel(it.Kind) != kindFilter) continue;
                    if (keyword.Length > 0 &&
                        (it.OriginalText == null || it.OriginalText.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0))
                        continue;

                    var idx = _grid.Rows.Add(_checked.Contains(it), KindLabel(it.Kind), it.OriginalText,
                        (it.OriginalText == null ? 0 : it.OriginalText.Length));
                    var row = _grid.Rows[idx];
                    row.Tag = it;
                    if (it.OriginalText != null) row.Cells[2].ToolTipText = it.OriginalText;
                }
            }
            finally
            {
                _rebuilding = false;
            }
            UpdateCount();
        }

        private void OnCellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_rebuilding || e.RowIndex < 0 || e.ColumnIndex != 0) return;
            var row = _grid.Rows[e.RowIndex];
            var it = row.Tag as TranslateItem;
            if (it == null) return;
            var v = row.Cells[0].Value;
            var isChecked = v is bool && (bool)v;
            if (isChecked) _checked.Add(it);
            else _checked.Remove(it);
            SyncCheckAll();
            UpdateCount();
        }

        /// <summary>同步“全选当前”勾选框状态（避免与逐行勾选不一致）。</summary>
        private void SyncCheckAll()
        {
            if (_rebuilding || _chkAll == null) return;
            _rebuilding = true;
            try
            {
                _chkAll.Checked = _grid.Rows.Count > 0 && AllVisibleChecked();
            }
            finally
            {
                _rebuilding = false;
            }
        }

        private void UpdateCount()
        {
            if (_lblCount == null) return;
            _lblCount.Text = string.Format("已勾选 {0} · 当前显示 {1} · 共 {2} 项",
                _checked.Count, _grid == null ? 0 : _grid.Rows.Count, _items.Count);
            if (_btnOk != null)
            {
                var ok = _checked.Count > 0;
                _btnOk.Enabled = ok;
                _btnOk.Text = ok ? string.Format("开始翻译（{0} 条）", _checked.Count) : "请至少勾选一项";
            }
        }

        private void SetAllVisible(bool state)
        {
            if (_rebuilding) return;
            _rebuilding = true;
            try
            {
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    var it = row.Tag as TranslateItem;
                    if (it == null) continue;
                    row.Cells[0].Value = state;
                    if (state) _checked.Add(it); else _checked.Remove(it);
                }
            }
            finally
            {
                _rebuilding = false;
            }
            UpdateCount();
        }

        private void InvertVisible()
        {
            _rebuilding = true;
            try
            {
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    var it = row.Tag as TranslateItem;
                    if (it == null) continue;
                    var now = row.Cells[0].Value is bool && (bool)row.Cells[0].Value;
                    var next = !now;
                    row.Cells[0].Value = next;
                    if (next) _checked.Add(it); else _checked.Remove(it);
                }
            }
            finally
            {
                _rebuilding = false;
            }
            SyncCheckAll();
            UpdateCount();
        }

        private bool AllVisibleChecked()
        {
            foreach (DataGridViewRow row in _grid.Rows)
            {
                var it = row.Tag as TranslateItem;
                if (it == null) continue;
                if (!_checked.Contains(it)) return false;
            }
            return true;
        }

        /// <summary>确认后把未勾选项标记为 Skipped（不翻译）。</summary>
        public void ApplySelections()
        {
            foreach (var it in _items)
            {
                if (!_checked.Contains(it)) it.Skipped = true;
            }
        }

        private static string KindLabel(TranslateTargetKind k)
        {
            switch (k)
            {
                case TranslateTargetKind.Text: return "文字";
                case TranslateTargetKind.MText: return "多行文字";
                case TranslateTargetKind.Dimension: return "尺寸";
                case TranslateTargetKind.Attribute: return "属性";
                case TranslateTargetKind.TableCell: return "表格";
                default: return k.ToString();
            }
        }
    }
}
