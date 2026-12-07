using System;
using System.Collections.Generic;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadTranslatePlugin.Models;

namespace CadTranslatePlugin.Writer
{
    /// <summary>
    /// C3：翻译历史与一键回滚。
    /// 保存最近一次回写前各实体的“原文 + 原几何快照”，可在后续一键把所有已翻译实体还原到翻译前状态。
    /// 设计：以 TranslateItem 为载体会话级存储（单例静态），只保留最近一批，避免内存膨胀。
    /// </summary>
    public sealed class TranslationHistory
    {
        private static readonly Lazy<TranslationHistory> Lazy = new Lazy<TranslationHistory>(() => new TranslationHistory());

        public static TranslationHistory Instance => Lazy.Value;

        private List<TranslateItem> _lastItems;
        private readonly object _lock = new object();

        /// <summary>记录本次回写的全部项目（含原文与原几何）。</summary>
        public void Record(IList<TranslateItem> items)
        {
            if (items == null) return;
            lock (_lock)
            {
                // 只复制需要的字段，避免持有外部可变对象
                _lastItems = new List<TranslateItem>();
                foreach (var it in items)
                {
                    var snap = new TranslateItem(it.ObjectId, it.Kind, it.OriginalText)
                    {
                        OriginalText = it.OriginalText,
                        TranslatedText = it.OriginalText, // 回滚即写回原文
                        OwnerBlockId = it.OwnerBlockId,
                        TableRow = it.TableRow,
                        TableCol = it.TableCol,
                        AttributeTag = it.AttributeTag,
                        OriginalGeometry = it.OriginalGeometry
                    };
                    _lastItems.Add(snap);
                }
            }
        }

        /// <summary>是否有可回滚的历史。</summary>
        public bool HasHistory
        {
            get { lock (_lock) return _lastItems != null && _lastItems.Count > 0; }
        }

        /// <summary>
        /// 回滚上一次翻译：把记录到的实体写回原文并还原几何参数。
        /// 仅还原仍存在的实体；被删除/改变的实体跳过。
        /// </summary>
        /// <returns>成功还原条数。</returns>
        public int RollbackLast(CancellationToken token)
        {
            List<TranslateItem> items;
            lock (_lock) { items = _lastItems; }

            if (items == null || items.Count == 0) return 0;

            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return 0;

            var restored = 0;
            using (var lockDoc = doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                try
                {
                    foreach (var item in items)
                    {
                        if (token.IsCancellationRequested) break;
                        if (item.ObjectId.IsErased || !item.ObjectId.IsValid || item.ObjectId.IsNull) continue;
                        try
                        {
                            RestoreItem(tr, item);
                            restored++;
                        }
                        catch (Exception)
                        {
                            // 单个实体还原失败不影响其余
                        }
                    }
                    tr.Commit();
                }
                catch (Exception)
                {
                    try { tr.Abort(); } catch { /* 忽略 */ }
                }
            }
            lock (_lock) { _lastItems = null; } // 回滚后清空，避免重复回滚
            return restored;
        }

        private static void RestoreItem(Transaction tr, TranslateItem item)
        {
            switch (item.Kind)
            {
                case TranslateTargetKind.Text:
                    var txt = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as DBText;
                    if (txt == null) return;
                    txt.TextString = item.OriginalText;
                    if (item.OriginalGeometry?.WidthFactor != null) txt.WidthFactor = item.OriginalGeometry.WidthFactor.Value;
                    if (item.OriginalGeometry?.Height != null) txt.Height = item.OriginalGeometry.Height.Value;
                    EntityWriter.RestoreTextStyle(tr, txt, item.OriginalGeometry?.TextStyleName);
                    break;

                case TranslateTargetKind.MText:
                    var mt = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as MText;
                    if (mt == null) return;
                    mt.Contents = item.OriginalText;
                    if (item.OriginalGeometry?.TextHeight != null) mt.TextHeight = item.OriginalGeometry.TextHeight.Value;
                    EntityWriter.RestoreTextStyle(tr, mt, item.OriginalGeometry?.TextStyleName);
                    break;

                case TranslateTargetKind.Dimension:
                    var dim = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as Dimension;
                    if (dim == null) return;
                    dim.DimensionText = item.OriginalGeometry?.OriginalText ?? item.OriginalText;
                    break;

                case TranslateTargetKind.Attribute:
                    if (item.OwnerBlockId.IsNull || !item.OwnerBlockId.IsValid) return;
                    var att = tr.GetObject(item.OwnerBlockId, OpenMode.ForWrite) as AttributeReference;
                    if (att == null) return;
                    att.TextString = item.OriginalText;
                    if (item.OriginalGeometry?.WidthFactor != null) att.WidthFactor = item.OriginalGeometry.WidthFactor.Value;
                    if (item.OriginalGeometry?.Height != null) att.Height = item.OriginalGeometry.Height.Value;
                    EntityWriter.RestoreTextStyle(tr, att, item.OriginalGeometry?.TextStyleName);
                    break;

                case TranslateTargetKind.TableCell:
                    var table = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as Table;
                    if (table == null || item.TableRow < 0 || item.TableCol < 0) return;
                    var cell = table.Cells[item.TableRow, item.TableCol];
                    if (!cell.IsNull)
                    {
                        cell.TextString = item.OriginalText;
                        if (item.OriginalGeometry?.TextHeight != null)
                        {
                            try { cell.TextHeight = item.OriginalGeometry.TextHeight.Value; }
                            catch (Exception) { }
                        }
                    }
                    break;
            }
        }
    }
}
