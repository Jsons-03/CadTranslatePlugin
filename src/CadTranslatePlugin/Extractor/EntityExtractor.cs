using System;
using System.Collections.Generic;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using CadTranslatePlugin.Config;
using CadTranslatePlugin.Models;

namespace CadTranslatePlugin.Extractor
{
    /// <summary>
    /// 实体提取器：全图模式遍历“模型空间 + 全部布局空间 + 各块定义内部”，按 DXF 类型判定目标实体，
    /// 避免打开直线、圆弧等无关对象（大图纸性能瓶颈主要在这里）。
    /// v1.15：修复全图取不到实体的问题——
    ///   1) 原实现把多类型过滤拼成非法嵌套的 &lt;OR 结构，多类型开启时 SelectAll 直接返回空；
    ///   2) 原实现只扫当前空间，其他布局与图块内部的文字全部漏掉。
    /// 所有读取在只读事务内完成，不修改数据库；支持 CancellationToken 取消。
    /// </summary>
    public sealed class EntityExtractor
    {
        private readonly AppConfig _config;
        private readonly EntityFilter _filter;

        /// <summary>已处理过的块定义（同一块被多次引用时只处理一次，避免重复条目）。</summary>
        private readonly HashSet<ObjectId> _visitedBlocks = new HashSet<ObjectId>();

        private int _spaceCount;
        private int _blockCount;
        private int _skippedXref;

        public EntityExtractor(AppConfig config)
        {
            _config = config;
            _filter = new EntityFilter(config);
        }

        /// <summary>最后一次扫描的范围摘要（供界面日志显示）。</summary>
        public string LastScanSummary { get; private set; } = string.Empty;

        /// <summary>
        /// 提取待翻译项。
        /// </summary>
        /// <param name="useSelection">true=使用当前选择集；false=全图</param>
        /// <param name="token">取消令牌</param>
        /// <param name="canceled">是否被用户取消</param>
        public List<TranslateItem> Extract(bool useSelection, CancellationToken token, out bool canceled)
        {
            canceled = false;
            var result = new List<TranslateItem>();
            _visitedBlocks.Clear();
            _spaceCount = 0;
            _blockCount = 0;
            _skippedXref = 0;
            LastScanSummary = string.Empty;

            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return result;

            using (var lockDoc = doc.LockDocument())
            {
                // 先取目标 id 集合（只读、无需打开实体）
                ObjectIdCollection ids;
                using (var tr0 = doc.Database.TransactionManager.StartTransaction())
                {
                    try
                    {
                        if (useSelection)
                        {
                            ids = GetSelectionIds(doc);
                            if (ids == null) { canceled = true; return result; }
                        }
                        else
                        {
                            ids = GetAllTargetIds(doc, tr0);
                        }
                    }
                    catch (Exception ex)
                    {
                        doc.Editor.WriteMessage("\n[CadTranslate] 提取失败: " + ex.Message);
                        try { tr0.Abort(); } catch { /* 忽略 */ }
                        return result;
                    }
                }

                // D5：超大图分块处理——每批打开 ChunkSize 个实体后提交并重启只读事务，
                // 避免一次性打开海量实体造成内存峰值。
                var chunk = _config.ChunkSize <= 0 ? 800 : _config.ChunkSize;
                var idList = new List<ObjectId>();
                foreach (ObjectId id in ids) idList.Add(id);

                var processed = 0;
                while (processed < idList.Count && !token.IsCancellationRequested)
                {
                    var take = Math.Min(chunk, idList.Count - processed);
                    var batch = idList.GetRange(processed, take);
                    processed += take;

                    using (var tr = doc.Database.TransactionManager.StartTransaction())
                    {
                        try
                        {
                            foreach (var id in batch)
                            {
                                if (token.IsCancellationRequested) break;
                                if (id.IsErased || !id.IsValid || id.IsNull) continue;
                                var dbObj = tr.GetObject(id, OpenMode.ForRead);
                                CollectFromEntity(tr, dbObj, id, result);
                            }
                            tr.Commit();
                        }
                        catch (Exception ex)
                        {
                            doc.Editor.WriteMessage("\n[CadTranslate] 提取失败: " + ex.Message);
                            try { tr.Abort(); } catch { /* 忽略 */ }
                        }
                    }
                }

                if (token.IsCancellationRequested) canceled = true;
            }

            if (!useSelection)
            {
                LastScanSummary = string.Format(
                    "扫描范围：{0} 个空间（模型 + 布局），{1} 个块定义内部；外部参照跳过 {2} 个。",
                    _spaceCount, _blockCount, _skippedXref);
            }
            return result;
        }

        private void CollectFromEntity(Transaction tr, DBObject dbObj, ObjectId id, List<TranslateItem> result)
        {
            switch (dbObj)
            {
                case DBText txt when _config.TranslateText:
                    AddTextItem(id, txt, string.Empty, result);
                    break;

                case MText mt when _config.TranslateMText:
                    if (_filter.LayerAllowed(mt.Layer))
                    {
                        var plain = mt.Contents; // 含格式码，翻译时保留格式码
                        if (!_filter.ShouldSkipText(StripMTextFormat(plain)))
                        {
                            var it = new TranslateItem(id, TranslateTargetKind.MText, plain);
                            it.ContextGroup = MakeGroup(_config.UseContextGrouping, "图层", mt.Layer);
                            result.Add(it);
                        }
                    }
                    break;

                case Dimension dim when _config.TranslateDimension:
                    CollectFromDimension(dim, id, result);
                    break;

                // 注意：Table 继承自 BlockReference，必须放在 BlockReference 之前，
                // 否则 Table 会被 BlockReference case 先匹配。
                case Table table when _config.TranslateTable:
                    CollectFromTable(table, id, result);
                    break;

                case BlockReference br:
                    CollectFromBlockReference(tr, br, id, result);
                    break;
            }
        }

        /// <summary>加入一条单行文字/属性文字项（含图层与过滤判定）。</summary>
        private void AddTextItem(ObjectId id, DBText txt, string contextGroup, List<TranslateItem> result)
        {
            if (txt == null) return;
            if (!_filter.LayerAllowed(txt.Layer)) return;
            if (_filter.ShouldSkipText(txt.TextString)) return;

            var it = new TranslateItem(id, TranslateTargetKind.Text, txt.TextString);
            // v1.16：包围盒改为回写时按需计算（提取阶段不再为每条文字求 Bounds，MTEXT 的包围盒计算很贵）
            it.ContextGroup = string.IsNullOrEmpty(contextGroup)
                ? MakeGroup(_config.UseContextGrouping, "图层", txt.Layer)
                : contextGroup;
            result.Add(it);
        }

        /// <summary>
        /// 尺寸标注：只翻译“附加说明文字”，数值/公差/单位/&lt;&gt; 占位符一律不送翻译、原样保留。
        /// 通过 DimensionOverride 解析，仅提取真正需要翻译的说明文字片段。
        /// </summary>
        private void CollectFromDimension(Dimension dim, ObjectId id, List<TranslateItem> result)
        {
            var dimText = dim.DimensionText;
            if (string.IsNullOrWhiteSpace(dimText)) return;
            if (!_filter.LayerAllowed(dim.Layer)) return;

            var ov = DimensionOverride.Parse(dimText);
            if (!ov.HasTranslatable) return; // 全是数值/公差/<>/符号 → 没有可翻译的说明文字，跳过

            // 用空格连接各可翻译片段作为送翻文本（绝大多数尺寸只有一段说明文字）
            var annotation = string.Join(" ", ov.OriginalTexts);
            if (_filter.ShouldSkipText(annotation)) return;

            var item = new TranslateItem(id, TranslateTargetKind.Dimension, annotation)
            {
                OriginalText = annotation,
                DimensionOverride = ov,
                ContextGroup = MakeGroup(_config.UseContextGrouping, "尺寸", dim.Layer)
            };
            result.Add(item);
        }

        private void CollectFromBlockReference(Transaction tr, BlockReference br, ObjectId id, List<TranslateItem> result)
        {
            if (!_filter.BlockAllowed(br.Name)) return;

            // 1) 块定义内部文字（TEXT/MTEXT，含嵌套块）——图框标题栏、图例多为块内文字而非属性
            CollectFromBlockDefinition(tr, br, 0, result);

            // 2) 块参照上的属性引用（图框/标题栏/明细表的可变字段）
            if (!_config.TranslateAttribute) return;

            foreach (ObjectId attId in br.AttributeCollection)
            {
                var att = tr.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                if (att == null) continue;
                if (!_filter.LayerAllowed(att.Layer)) continue;
                var text = att.TextString;
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (_filter.ShouldSkipText(text)) continue;

                var item = new TranslateItem(id, TranslateTargetKind.Attribute, text)
                {
                    OwnerBlockId = attId,
                    AttributeTag = att.Tag
                };
                item.ContextGroup = MakeGroup(_config.UseContextGrouping, "图框", br.Name);
                result.Add(item);
            }
        }

        /// <summary>
        /// 递归读取块定义内部的单行文字与多行文字。
        /// 同一块定义被多个块参照引用时只处理一次（写回的是块定义，一处改动对所有引用生效）。
        /// 外部参照（XREF）与匿名块（动态块 *U、标注块 *D 等）跳过：前者为只读外部文件，
        /// 后者由动态参数驱动，直接改其内部文字会与可见性状态冲突。
        /// </summary>
        private void CollectFromBlockDefinition(Transaction tr, BlockReference br, int depth, List<TranslateItem> result)
        {
            if (depth > 5) return;

            ObjectId btrId;
            try { btrId = br.BlockTableRecord; }
            catch (Exception) { return; }
            if (btrId.IsNull || !btrId.IsValid) return;
            if (!_visitedBlocks.Add(btrId)) return; // 已处理过同一块定义

            BlockTableRecord btr;
            try { btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead); }
            catch (Exception) { _visitedBlocks.Remove(btrId); return; }

            if (btr.IsFromExternalReference)
            {
                _skippedXref++;
                return;
            }
            if (btr.IsAnonymous || btr.Name.StartsWith("*")) return;

            _blockCount++;
            var group = MakeGroup(_config.UseContextGrouping, "图块", btr.Name);

            foreach (ObjectId cid in btr)
            {
                if (cid.IsNull || !cid.IsValid || cid.IsErased) continue;

                string dxf;
                try { dxf = cid.ObjectClass.DxfName.ToUpperInvariant(); }
                catch (Exception) { continue; }

                if (dxf == "TEXT" && _config.TranslateText)
                {
                    var t = tr.GetObject(cid, OpenMode.ForRead) as DBText;
                    if (t == null) continue;
                    if (_filter.ShouldSkipText(t.TextString)) continue;
                    if (!_filter.LayerAllowed(t.Layer)) continue;
                    var it = new TranslateItem(cid, TranslateTargetKind.Text, t.TextString);
                    it.ContextGroup = group;
                    it.OwnerBlockId = btrId; // 标记所属块定义，回写时先打开宿主块记录
                    result.Add(it);
                }
                else if (dxf == "MTEXT" && _config.TranslateMText)
                {
                    var m = tr.GetObject(cid, OpenMode.ForRead) as MText;
                    if (m == null) continue;
                    if (!_filter.LayerAllowed(m.Layer)) continue;
                    if (_filter.ShouldSkipText(StripMTextFormat(m.Contents))) continue;
                    var it = new TranslateItem(cid, TranslateTargetKind.MText, m.Contents);
                    it.ContextGroup = group;
                    it.OwnerBlockId = btrId;
                    result.Add(it);
                }
                else if (dxf == "INSERT")
                {
                    var nested = tr.GetObject(cid, OpenMode.ForRead) as BlockReference;
                    if (nested == null) continue;
                    if (!_filter.BlockAllowed(nested.Name)) continue;
                    CollectFromBlockDefinition(tr, nested, depth + 1, result);
                }
            }
        }

        /// <summary>
        /// B1：读取实体的真实几何显示尺寸（包围盒 X/Y 跨度）。失败返回 0。
        /// v1.16：不再在提取阶段调用，改为回写时按需计算（见 EntityWriter.EnsureGeomWidth）。
        /// </summary>
        internal static void GetGeomSize(Entity ent, out double width, out double height)
        {
            width = 0;
            height = 0;
            try
            {
                if (ent == null || !ent.Bounds.HasValue) return;
                var b = ent.Bounds.Value;
                width = Math.Abs(b.MaxPoint.X - b.MinPoint.X);
                height = Math.Abs(b.MaxPoint.Y - b.MinPoint.Y);
            }
            catch (Exception)
            {
                width = 0;
                height = 0;
            }
        }

        /// <summary>B1：只取宽度（保留原接口，内部转调 GetGeomSize）。</summary>
        internal static double GetGeomWidth(Entity ent)
        {
            double w, h;
            GetGeomSize(ent, out w, out h);
            return w;
        }

        /// <summary>
        /// A1：构造上下文分组名。enabled=false 时返回空（关闭分组）。
        /// </summary>
        /// <param name="enabled">是否启用上下文分组</param>
        /// <param name="category">分类名（如 图层/图框/尺寸/表格）</param>
        /// <param name="name">具体名称（图层名/块名），可空</param>
        private static string MakeGroup(bool enabled, string category, string name)
        {
            if (!enabled) return string.Empty;
            if (string.IsNullOrWhiteSpace(name)) return category;
            return category + "-" + name;
        }

        private void CollectFromTable(Table table, ObjectId id, List<TranslateItem> result)
        {
            if (!_filter.LayerAllowed(table.Layer)) return;
            var startRow = _config.TranslateTableHeader ? 0 : 1;
            var rowCount = table.Rows.Count;
            var colCount = table.Columns.Count;
            for (var r = startRow; r < rowCount; r++)
            {
                for (var c = 0; c < colCount; c++)
                {
                    Cell cell;
                    try { cell = table.Cells[r, c]; }
                    catch (Exception) { continue; }

                    // 跳过合并单元格中非左上角的部分（避免重复翻译同一合并区）
                    var range = cell.GetMergeRange();
                    if (range.TopRow != r || range.LeftColumn != c) continue;

                    try
                    {
                        var text = cell.TextString;
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        if (_filter.ShouldSkipText(text)) continue;
                        var item = new TranslateItem(id, TranslateTargetKind.TableCell, text)
                        {
                            TableRow = r,
                            TableCol = c
                        };
                        item.ContextGroup = MakeGroup(_config.UseContextGrouping, "表格", null);
                        result.Add(item);
                    }
                    catch (Exception)
                    {
                        // 某些合并/空单元格读取可能抛异常，跳过
                    }
                }
            }
        }

        /// <summary>去除 MTEXT 的格式控制码，仅用于“是否应翻译”的判断（如是否纯数字）。</summary>
        public static string StripMTextFormat(string contents)
        {
            if (string.IsNullOrEmpty(contents)) return contents;
            // 移除 {…} 格式组、\f 字体、\C 颜色、\P 换行等控制码，保留可见文字
            var sb = new System.Text.StringBuilder(contents.Length);
            var i = 0;
            while (i < contents.Length)
            {
                var c = contents[i];
                if (c == '\\' && i + 1 < contents.Length)
                {
                    // 跳过转义控制序列（\P、\f、\C、\H、\W 等），直到空格或分号
                    i += 2;
                    while (i < contents.Length && contents[i] != ' ' && contents[i] != ';' && contents[i] != '{' && contents[i] != '}')
                    {
                        i++;
                    }
                    continue;
                }
                if (c == '{' || c == '}')
                {
                    i++;
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private ObjectIdCollection GetSelectionIds(Document doc)
        {
            var ed = doc.Editor;
            var psr = ed.GetSelection(); // 提示用户选择
            if (psr.Status != PromptStatus.OK) return null;
            return new ObjectIdCollection(psr.Value.GetObjectIds());
        }

        /// <summary>
        /// 全图取目标实体：遍历模型空间与所有布局的图纸空间，再逐个按 DXF 类型判定。
        /// 不复用 Editor.SelectAll——它只在当前空间生效，且类型过滤为 OR 组合时极易写错结构，
        /// 这正是旧版“全图翻译识别不到图纸文本”的直接原因。
        /// </summary>
        private ObjectIdCollection GetAllTargetIds(Document doc, Transaction tr)
        {
            var ids = new ObjectIdCollection();
            var db = doc.Database;
            var spaces = new List<ObjectId>();

            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var modelSpaceId = bt[BlockTableRecord.ModelSpace];
            spaces.Add(modelSpaceId);

            var layouts = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in layouts)
            {
                Layout lay;
                try { lay = (Layout)tr.GetObject(entry.Value, OpenMode.ForRead); }
                catch (Exception) { continue; }

                var btrId = lay.BlockTableRecordId;
                if (btrId.IsNull || !btrId.IsValid) continue;

                var exists = false;
                foreach (var s in spaces)
                {
                    if (s.Equals(btrId)) { exists = true; break; }
                }
                if (!exists) spaces.Add(btrId);
            }

            _spaceCount = spaces.Count;

            foreach (var btrId in spaces)
            {
                try
                {
                    var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                    foreach (ObjectId eid in btr)
                    {
                        if (IsTargetEntity(eid)) ids.Add(eid);
                    }
                }
                catch (Exception)
                {
                    // 单个空间读取失败不影响其他空间
                }
            }
            return ids;
        }

        /// <summary>按 DXF 类型与当前开关判定是否为目标实体（不打开实体，性能开销极小）。</summary>
        private bool IsTargetEntity(ObjectId id)
        {
            string dxf;
            try
            {
                if (id.IsNull || !id.IsValid || id.IsErased) return false;
                dxf = id.ObjectClass.DxfName.ToUpperInvariant();
            }
            catch (Exception)
            {
                return false;
            }

            switch (dxf)
            {
                case "TEXT": return _config.TranslateText;
                case "MTEXT": return _config.TranslateMText;
                case "DIMENSION": return _config.TranslateDimension;
                // 块参照需要处理内部文字与属性，任一相关开关打开即纳入
                case "INSERT": return _config.TranslateAttribute || _config.TranslateText || _config.TranslateMText;
                case "ACAD_TABLE": return _config.TranslateTable;
                default: return false;
            }
        }
    }
}
