using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using CadTranslatePlugin.Models;
using CadTranslatePlugin.Translation;

namespace CadTranslatePlugin.UI
{
    /// <summary>
    /// 人工修正译文对话框（增强版）：
    /// 增加行状态、关键字搜索、「只看已修改」、批量清空修正、按当前译文恢复，以及全文 ToolTip。
    /// 学习逻辑不变：把与当前译文不同的修正写入本地缓存。
    /// </summary>
    public sealed class CorrectionDialog : Form
    {
        private readonly List<TranslateItem> _items;
        private readonly TranslateOrchestrator _orchestrator;
        private DataGridView _grid;
        private readonly Dictionary<TranslateItem, string> _corrections = new Dictionary<TranslateItem, string>();
        private TextBox _search;
        private CheckBox _chkOnlyChanged;
        private Label _lblCount;
        private bool _rebuilding;
        private int _learned;

        public CorrectionDialog(List<TranslateItem> items, TranslateOrchestrator orchestrator)
        {
            _items = items == null ? new List<TranslateItem>() : items;
            _orchestrator = orchestrator;
            BuildUi();
            RebuildRows();
        }

        private void BuildUi()
        {
            Text = "人工修正译文（学习回缓存）";
            UiStyle.InitForm(this);
            StartPosition = FormStartPosition.CenterScreen;
            Size = UiStyle.Sz(900, 600);
            MinimumSize = UiStyle.Sz(720, 420);
            MinimizeBox = false;

            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = UiStyle.S(44),
                ColumnCount = 5,
                Padding = new Padding(10, 8, 10, 0),
                BackColor = Color.White
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(120)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(116)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(116)));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(200)));

            _search = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 1, 8, 3) };
            _search.TextChanged += (s, e) => RebuildRows();
            bar.Controls.Add(_search, 0, 0);

            _chkOnlyChanged = new CheckBox { Text = "只看已修改", AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 6, 0) };
            _chkOnlyChanged.CheckedChanged += (s, e) => RebuildRows();
            bar.Controls.Add(_chkOnlyChanged, 1, 0);

            var btnClearAll = new Button { Text = "清空全部", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(0, 1, 6, 3) };
            UiStyle.Secondary(btnClearAll);
            btnClearAll.Click += (s, e) => ClearAllCorrections();
            bar.Controls.Add(btnClearAll, 2, 0);

            var btnRestore = new Button { Text = "恢复选中行", Dock = DockStyle.Fill, Font = UiStyle.FontSmall, Margin = new Padding(0, 1, 6, 3) };
            UiStyle.Secondary(btnRestore);
            btnRestore.Click += (s, e) => RestoreSelectedRows();
            bar.Controls.Add(btnRestore, 3, 0);

            _lblCount = new Label
            {
                Text = "共 0 条",
                Dock = DockStyle.Fill,
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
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
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "状态",
                Width = UiStyle.S(78),
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "原文",
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = 45,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "当前译文",
                ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = 45,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "修正译文（可编辑）",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = 60,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            _grid.CellValueChanged += OnCellValueChanged;
            _grid.CellEndEdit += (s, e) => UpdateRowStatus(e.RowIndex);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 0) };
            body.Controls.Add(_grid);

            var bottom = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = UiStyle.S(52),
                ColumnCount = 2,
                Padding = new Padding(10, 6, 10, 8),
                BackColor = Color.White
            };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.S(320)));

            var tip = new Label
            {
                Text = "在“修正译文”列填写更准确的译文，保存后写入本地缓存，下次相同原文直接复用、不再调用 API。",
                Dock = DockStyle.Fill,
                ForeColor = UiStyle.TextMuted,
                Font = UiStyle.FontSmall,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            bottom.Controls.Add(tip, 0, 0);

            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var btnCancel = new Button { Text = "关闭", Width = UiStyle.S(88), DialogResult = DialogResult.Cancel, Margin = new Padding(6, 0, 0, 0) };
            UiStyle.Secondary(btnCancel);
            var btnOk = new Button { Text = "保存修正并学习", Width = UiStyle.S(148), DialogResult = DialogResult.OK, Margin = new Padding(6, 0, 0, 0) };
            UiStyle.Primary(btnOk);
            flow.Controls.Add(btnCancel);
            flow.Controls.Add(btnOk);
            bottom.Controls.Add(flow, 1, 0);

            Controls.Add(body);
            Controls.Add(bar);
            Controls.Add(bottom);
        }

        // ==================== 行数据 ====================

        private void RebuildRows()
        {
            if (_grid == null) return;
            _rebuilding = true;
            try
            {
                _grid.Rows.Clear();
                var keyword = _search == null ? string.Empty : _search.Text.Trim();
                var onlyChanged = _chkOnlyChanged != null && _chkOnlyChanged.Checked;

                foreach (var it in _items)
                {
                    if (it == null || it.Skipped) continue;
                    var corrected = CorrectionOf(it);
                    var isChanged = corrected.Length > 0 &&
                                    !string.Equals(corrected, (it.TranslatedText == null ? string.Empty : it.TranslatedText).Trim(), StringComparison.Ordinal);
                    if (onlyChanged && !isChanged) continue;
                    if (keyword.Length > 0 && !MatchesSearch(it, corrected, keyword)) continue;

                    var idx = _grid.Rows.Add(StatusOf(it, corrected), it.OriginalText, it.TranslatedText ?? string.Empty, corrected);
                    var row = _grid.Rows[idx];
                    row.Tag = it;
                    row.Cells[1].ToolTipText = it.OriginalText ?? string.Empty;
                    row.Cells[2].ToolTipText = it.TranslatedText ?? string.Empty;
                    if (it.ErrorMessage != null) row.Cells[0].ToolTipText = it.ErrorMessage;
                    if (isChanged) row.DefaultCellStyle.BackColor = Color.FromArgb(246, 250, 255);
                }
            }
            finally
            {
                _rebuilding = false;
            }
            UpdateCount();
        }

        private string CorrectionOf(TranslateItem it)
        {
            string v;
            return _corrections.TryGetValue(it, out v) && v != null ? v.Trim() : string.Empty;
        }

        private static bool MatchesSearch(TranslateItem it, string corrected, string keyword)
        {
            if (it.OriginalText != null && it.OriginalText.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (it.TranslatedText != null && it.TranslatedText.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return corrected != null && corrected.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string StatusOf(TranslateItem it, string corrected)
        {
            if (!it.Succeeded && !string.IsNullOrEmpty(it.ErrorMessage)) return "失败";
            var current = (it.TranslatedText == null ? string.Empty : it.TranslatedText).Trim();
            if (corrected.Length > 0 && !string.Equals(corrected, current, StringComparison.Ordinal)) return "已修正";
            return "原样";
        }

        private void OnCellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_rebuilding || e.RowIndex < 0 || e.ColumnIndex != 3) return;
            var row = _grid.Rows[e.RowIndex];
            var it = row.Tag as TranslateItem;
            if (it == null) return;
            var v = row.Cells[3].Value == null ? string.Empty : row.Cells[3].Value.ToString().Trim();
            if (v.Length == 0) _corrections.Remove(it);
            else _corrections[it] = v;
            UpdateRowStatus(e.RowIndex);
            UpdateCount();
        }

        private void UpdateRowStatus(int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= _grid.Rows.Count) return;
            var row = _grid.Rows[rowIndex];
            var it = row.Tag as TranslateItem;
            if (it == null) return;
            var corrected = CorrectionOf(it);
            row.Cells[0].Value = StatusOf(it, corrected);
            var isChanged = corrected.Length > 0 &&
                            !string.Equals(corrected, (it.TranslatedText == null ? string.Empty : it.TranslatedText).Trim(), StringComparison.Ordinal);
            row.DefaultCellStyle.BackColor = isChanged ? Color.FromArgb(246, 250, 255) : Color.White;
        }

        private void UpdateCount()
        {
            if (_lblCount == null) return;
            var changed = 0;
            foreach (var it in _items)
            {
                if (it == null || it.Skipped) continue;
                var c = CorrectionOf(it);
                if (c.Length == 0) continue;
                if (!string.Equals(c, (it.TranslatedText == null ? string.Empty : it.TranslatedText).Trim(), StringComparison.Ordinal)) changed++;
            }
            _lblCount.Text = string.Format("共 {0} 条 · 已修正 {1} 条 · 显示 {2} 条",
                CountUsable(), changed, _grid.Rows.Count);
        }

        private int CountUsable()
        {
            var n = 0;
            foreach (var it in _items) if (it != null && !it.Skipped) n++;
            return n;
        }

        private void ClearAllCorrections()
        {
            if (_corrections.Count == 0) return;
            if (MessageBox.Show("确定清空全部已填写的修正译文？", "清空修正",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _corrections.Clear();
            RebuildRows();
        }

        private void RestoreSelectedRows()
        {
            if (_grid.SelectedRows.Count == 0)
            {
                MessageBox.Show("请先在表格中选中要恢复的行。", "恢复原文", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            foreach (DataGridViewRow row in _grid.SelectedRows)
            {
                var it = row.Tag as TranslateItem;
                if (it != null) _corrections.Remove(it);
            }
            RebuildRows();
        }

        /// <summary>把用户在“修正译文”列填写且发生变化的译文，逐一学习回缓存。</summary>
        public void LearnCorrections()
        {
            _learned = 0;
            foreach (var it in _items)
            {
                if (it == null || it.Skipped) continue;
                var corrected = CorrectionOf(it);
                if (corrected.Length == 0) continue;
                if (string.Equals(corrected, (it.TranslatedText == null ? string.Empty : it.TranslatedText).Trim(), StringComparison.Ordinal)) continue;
                if (_orchestrator != null && _orchestrator.LearnCorrection(it, corrected)) _learned++;
            }
        }

        public int LearnedCount { get { return _learned; } }
    }
}
