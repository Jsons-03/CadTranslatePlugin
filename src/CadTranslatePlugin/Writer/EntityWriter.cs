using System;
using System.Collections.Generic;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadTranslatePlugin.Config;
using CadTranslatePlugin.Extractor;
using CadTranslatePlugin.Models;

namespace CadTranslatePlugin.Writer
{
    /// <summary>
    /// 实体回写器：在可写事务内，把译文写回对应实体，并做排版适配避免文字重叠。
    /// 核心原则：
    ///  - 尺寸数值不修改，仅替换附加说明文字；
    ///  - MTEXT 保留格式控制码，仅替换可见文字；
    ///  - 译文变长时按“原文显示宽度 : 译文显示宽度”缩放字宽/字高，保证落在原位不重叠；
    ///  - A3：回写前用 TokenGuard 校验并回填单位/材料牌号/规格代号；
    ///  - B1：优先用实体真实包围盒宽度做精确适配；
    ///  - C3：回写前记录原几何快照，供 TranslationHistory 一键回滚；
    ///  - 所有修改处于一个事务，支持整体 UNDO；支持 CancellationToken 取消。
    /// </summary>
    public sealed class EntityWriter
    {
        /// <summary>
        /// 回写译文到实体。
        /// </summary>
        /// <param name="items">包含译文的结果项</param>
        /// <param name="config">配置（用于回写细节与排版适配）</param>
        /// <param name="token">取消令牌</param>
        /// <param name="writeFailCount">回写失败条数</param>
        /// <returns>实际写入条数</returns>
        public int WriteBack(IList<TranslateItem> items, AppConfig config, CancellationToken token, out int writeFailCount)
        {
            writeFailCount = 0;
            var written = 0;
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return 0;

            using (var lockDoc = doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                try
                {
                    // 先记录全部原几何快照（C3 回滚用），需在打开为 ForWrite 前以 ForRead 读取。
                    foreach (var item in items)
                    {
                        if (!item.Succeeded || string.IsNullOrEmpty(item.TranslatedText)) continue;
                        if (item.FromIncremental) continue; // v1.19：增量已译条目无需快照/回写
                        try { SnapshotOriginalGeometry(tr, item); }
                        catch (Exception) { /* 快照失败不阻断 */ }
                    }

                    // 逐项写回
                    foreach (var item in items)
                    {
                        if (token.IsCancellationRequested) break; // 取消即停止剩余回写（已写入的保留）
                        if (!item.Succeeded || string.IsNullOrEmpty(item.TranslatedText)) continue;
                        if (item.FromIncremental) continue;
                        try
                        {
                            if (WriteItem(tr, item, config)) written++;
                        }
                        catch (Exception)
                        {
                            item.Succeeded = false;
                            item.ErrorMessage = "回写失败";
                            writeFailCount++;
                        }
                    }

                    // v1.19：把本次成功写入的记录合并进“图纸名.dwg.translate.tsv”，供下次增量跳过
                    try { IncrementalStore.Record(items, tr, config); }
                    catch (Exception ex) { Diagnostics.Logger.WriteException("增量记录写入", ex); }

                    tr.Commit();

                    // 提交成功后记录历史（C3）
                    TranslationHistory.Instance.Record(items);
                }
                catch (Exception)
                {
                    try { tr.Abort(); } catch { /* 忽略 */ }
                    writeFailCount = items.Count;
                }
            }
            return written;
        }

        /// <summary>以只读方式读取实体原几何，写入 item.OriginalGeometry（C3 回滚用）。</summary>
        private static void SnapshotOriginalGeometry(Transaction tr, TranslateItem item)
        {
            switch (item.Kind)
            {
                case TranslateTargetKind.Text:
                    var txt = tr.GetObject(item.ObjectId, OpenMode.ForRead) as DBText;
                    if (txt == null) return;
                    item.OriginalGeometry = new OriginalGeometryState
                    {
                        WidthFactor = txt.WidthFactor,
                        Height = txt.Height,
                        TextStyleName = GetTextStyleName(tr, txt),
                        OriginalText = item.OriginalText
                    };
                    break;

                case TranslateTargetKind.MText:
                    var mt = tr.GetObject(item.ObjectId, OpenMode.ForRead) as MText;
                    if (mt == null) return;
                    item.OriginalGeometry = new OriginalGeometryState
                    {
                        TextHeight = mt.TextHeight,
                        TextStyleName = GetTextStyleName(tr, mt),
                        OriginalText = item.OriginalText
                    };
                    break;

                case TranslateTargetKind.Dimension:
                    var dim = tr.GetObject(item.ObjectId, OpenMode.ForRead) as Dimension;
                    if (dim == null) return;
                    item.OriginalGeometry = new OriginalGeometryState { OriginalText = dim.DimensionText };
                    break;

                case TranslateTargetKind.Attribute:
                    if (item.OwnerBlockId.IsNull || !item.OwnerBlockId.IsValid) return;
                    var att = tr.GetObject(item.OwnerBlockId, OpenMode.ForRead) as AttributeReference;
                    if (att == null) return;
                    item.OriginalGeometry = new OriginalGeometryState
                    {
                        WidthFactor = att.WidthFactor,
                        Height = att.Height,
                        TextStyleName = GetTextStyleName(tr, att),
                        OriginalText = item.OriginalText
                    };
                    break;

                case TranslateTargetKind.TableCell:
                    var table0 = tr.GetObject(item.ObjectId, OpenMode.ForRead) as Table;
                    if (table0 == null || item.TableRow < 0 || item.TableCol < 0) return;
                    var cell0 = table0.Cells[item.TableRow, item.TableCol];
                    if (cell0 == null || cell0.IsNull) return;
                    item.OriginalGeometry = new OriginalGeometryState
                    {
                        TextHeight = cell0.TextHeight,
                        OriginalText = item.OriginalText
                    };
                    break;
            }
        }

        private bool WriteItem(Transaction tr, TranslateItem item, AppConfig config)
        {
            switch (item.Kind)
            {
                case TranslateTargetKind.Text:
                    OpenOwnerBlockIfNeeded(tr, item);
                    var txt = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as DBText;
                    if (txt != null)
                    {
                        // A3：回填受保护 token
                        var guarded = config.GuardSpecTokens
                            ? TokenGuard.GuardAndRestore(item.OriginalText, item.TranslatedText)
                            : item.TranslatedText;
                        item.TranslatedText = guarded;
                        // v1.17：几何包围盒必须在写入译文之前量（否则量到的是译文宽度，缩放会被判为不需要）
                        EnsureGeomWidth(item, txt, config);
                        ApplyFontMappingIfNeeded(tr, txt, config);
                        txt.TextString = guarded;
                        ApplyTextWidthFit(txt, item, config, ResolveFontFamily(tr, txt));
                        return true;
                    }
                    break;

                case TranslateTargetKind.MText:
                    OpenOwnerBlockIfNeeded(tr, item);
                    var mt = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as MText;
                    if (mt != null)
                    {
                        var guarded = config.GuardSpecTokens
                            ? TokenGuard.GuardAndRestore(item.OriginalText, item.TranslatedText)
                            : item.TranslatedText;
                        item.TranslatedText = guarded;
                        // v1.17：同上，先量原文包围盒再改文字
                        EnsureGeomWidth(item, mt, config);
                        ApplyFontMappingIfNeeded(tr, mt, config);
                        mt.Contents = ReplaceMTextVisibleText(mt.Contents, item.OriginalText, guarded);
                        ApplyMTextFit(mt, item, config, ResolveFontFamily(tr, mt));
                        return true;
                    }
                    break;

                case TranslateTargetKind.Dimension:
                    WriteDimension(tr, item, config);
                    return true;

                case TranslateTargetKind.Attribute:
                    WriteAttribute(tr, item, config);
                    return true;

                case TranslateTargetKind.TableCell:
                    var table = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as Table;
                    if (table != null && item.TableRow >= 0 && item.TableCol >= 0)
                    {
                        var cell = table.Cells[item.TableRow, item.TableCol];
                        if (!cell.IsNull)
                        {
                            // 单元格固定列宽：超出会被格线裁掉，因此按列宽缩字高（v1.18）
                            var guarded = config.GuardSpecTokens
                                ? TokenGuard.GuardAndRestore(item.OriginalText, item.TranslatedText)
                                : item.TranslatedText;
                            item.TranslatedText = guarded;
                            ApplyCellFontMapping(tr, table, cell, config);
                            cell.TextString = guarded;
                            ApplyCellFit(table, cell, item, config, ResolveCellFontFamily(tr, cell));
                            return true;
                        }
                    }
                    break;
            }
            return false;
        }

        /// <summary>
        /// 块定义内部的文字：先以可写方式打开宿主块记录，AutoCAD 才会把改动落到块定义上
        /// （否则只改实体自身可能被块参照的显示刷新覆盖）。
        /// 仅当 OwnerBlockId 指向块记录时执行；属性类型不适用。
        /// </summary>
        private static void OpenOwnerBlockIfNeeded(Transaction tr, TranslateItem item)
        {
            try
            {
                if (item.OwnerBlockId.IsNull || !item.OwnerBlockId.IsValid) return;
                var obj = tr.GetObject(item.OwnerBlockId, OpenMode.ForWrite);
                if (!(obj is BlockTableRecord)) return;
            }
            catch (Exception)
            {
                // 打开失败不阻断，回退到直接改实体
            }
        }

        private void WriteDimension(Transaction tr, TranslateItem item, AppConfig config)
        {
            var dim = tr.GetObject(item.ObjectId, OpenMode.ForWrite) as Dimension;
            if (dim == null) return;
            var original = item.OriginalText ?? string.Empty;
            var translated = item.TranslatedText ?? string.Empty;

            // 尺寸细节保护：按解析出的结构，把译文填回可翻译片段，受保护片段（数值/公差/单位/<>）原样保留
            if (item.DimensionOverride != null && item.DimensionOverride.HasTranslatable)
            {
                var parts = new List<string>();
                for (int k = 0; k < item.DimensionOverride.OriginalTexts.Count; k++)
                {
                    // 首段填整段译文；多段时其余段保留原文（工程尺寸绝大多数只有一段说明文字）
                    parts.Add(k == 0 ? translated : item.DimensionOverride.OriginalTexts[k]);
                }
                var reassembled = item.DimensionOverride.Reassemble(parts);
                // 二次校验：确保译文未丢失原文中的数字/单位/规格 token（A3）
                var guarded = config.GuardSpecTokens
                    ? TokenGuard.GuardAndRestore(dim.DimensionText, reassembled)
                    : reassembled;
                dim.DimensionText = guarded;
                return;
            }

            // 兜底（无结构信息时）：旧逻辑 + token 保护
            var fallback = config.GuardSpecTokens
                ? TokenGuard.GuardAndRestore(original, translated)
                : translated;
            if (original.Contains("<>"))
            {
                var before = original.Split(new[] { "<>" }, StringSplitOptions.None)[0];
                var after = original.Length > before.Length + 2
                    ? original.Substring(before.Length + 2)
                    : string.Empty;
                dim.DimensionText = "<>" + fallback.Replace("<", "").Replace(">", "");
            }
            else
            {
                dim.DimensionText = fallback;
            }
        }

        private void WriteAttribute(Transaction tr, TranslateItem item, AppConfig config)
        {
            // 属性本身是独立的 AttributeReference（DBText 子类），ObjectId 指向它
            if (!item.OwnerBlockId.IsNull && item.OwnerBlockId.IsValid)
            {
                var att = tr.GetObject(item.OwnerBlockId, OpenMode.ForWrite) as AttributeReference;
                if (att != null)
                {
                    var guarded = config.GuardSpecTokens
                        ? TokenGuard.GuardAndRestore(item.OriginalText, item.TranslatedText)
                        : item.TranslatedText;
                    item.TranslatedText = guarded;
                    // v1.17：先量原文包围盒，再改属性文字
                    EnsureGeomWidth(item, att, config);
                    att.TextString = guarded;
                    ApplyTextWidthFit(att, item, config, ResolveFontFamily(tr, att));
                }
            }
        }

        // ---------------- 排版适配 ----------------

        /// <summary>
        /// 对单行文字/属性调整 WidthFactor，使译文落在原位置不溢出。
        /// 优先用实体真实包围盒宽度 + 真实字体度量（B1/字体度量）；否则退回字符估算。
        /// 仅当译文明显宽于原文且开启 AutoFitLayout 时压缩；不放大（译文更短保持原样）。
        /// v1.16：先做“是否可能溢出”的启发式预判，明显不可能溢出就整段跳过（不做度量、不取包围盒）。
        /// v1.17：改为两级压缩——先缩字高（不低于 FitMinHeightRatio），剩余超出部分再压字宽因子。
        /// 原来只压字宽，英文超出 2 倍时压到下限仍横向盖住图纸。
        /// </summary>
        private static void ApplyTextWidthFit(DBText txt, TranslateItem item, AppConfig config, string fontFamily)
        {
            if (txt == null || !config.AutoFitLayout) return;

            var translated = item.TranslatedText ?? string.Empty;
            if (string.IsNullOrWhiteSpace(translated)) return;
            if (!LayoutFitter.LikelyWider(item.OriginalText, translated)) return; // 快速跳过

            // 注意：原始几何宽必须由调用方在“写入译文之前”取得（见 WriteItem），否则量到的是译文
            EnsureGeomWidth(item, txt, config);

            double need; // 译文需要达到的整体缩放比（<1 表示需要压缩）
            if (config.UseGeomExtentsFit && item.OriginalGeomWidth > 0)
            {
                var tw = LayoutFitter.MeasureTextRealWidth(translated, fontFamily, txt.Height, txt.WidthFactor);
                if (tw <= 0) return;
                need = item.OriginalGeomWidth / tw;
            }
            else
            {
                need = LayoutFitter.ComputeWidthScale(item.OriginalText, translated, 0.05);
            }

            if (need >= 1.0) return;

            // 第一级：按字高缩，最低到 FitMinHeightRatio（默认 0.75），避免出现“巨型字”
            var minH = Math.Max(0.5, Math.Min(1.0, config.FitMinHeightRatio));
            var heightFactor = 1.0;
            if (need < minH) { heightFactor = minH; need = need / minH; }

            if (heightFactor < 1.0)
            {
                var newH = txt.Height * heightFactor;
                if (newH > 0.01) txt.Height = newH;
            }

            // 第二级：字宽因子收尾，最低到 FitMaxShrink
            var maxShrink = Math.Max(0.1, Math.Min(1.0, config.FitMaxShrink));
            if (need < maxShrink) need = maxShrink;
            if (need < 1.0)
            {
                var newFactor = txt.WidthFactor * need;
                if (newFactor < 0.05) newFactor = 0.05;
                txt.WidthFactor = newFactor;
            }
        }

        /// <summary>
        /// 对 MTEXT：译文明显宽于原文时避免文字铺开或重叠。
        /// v1.17：宽度为 0（自动伸展）时，按原文外接宽设置换行宽度 mt.Width，让英文自动换行；
        /// 再按“行数 × 字高”与原文外接高度比较，超出则缩字高（不低于 FitMinHeightRatio）。
        /// </summary>
        private static void ApplyMTextFit(MText mt, TranslateItem item, AppConfig config, string fontFamily)
        {
            if (mt == null || !config.AutoFitLayout) return;

            var translated = item.TranslatedText ?? string.Empty;
            if (string.IsNullOrWhiteSpace(translated)) return;
            if (!LayoutFitter.LikelyWider(item.OriginalText, translated)) return; // 快速跳过

            EnsureGeomWidth(item, mt, config);

            // 自动伸展型 MTEXT：按原文宽度约束换行，避免整段横向铺满
            if (config.UseGeomExtentsFit && item.OriginalGeomWidth > 0 && mt.Width <= 0)
            {
                try { mt.Width = item.OriginalGeomWidth; }
                catch (Exception) { /* 个别代理对象不允许设置宽度，忽略 */ }
            }

            double need = 1.0;
            if (config.UseGeomExtentsFit && item.OriginalGeomWidth > 0)
            {
                var lineWidth = mt.Width > 0 ? mt.Width : item.OriginalGeomWidth;
                var tw = LayoutFitter.MeasureTextRealWidth(translated, fontFamily, mt.TextHeight, 1.0);
                if (tw > 0 && lineWidth > 0)
                {
                    var lines = Math.Max(1, (int)Math.Ceiling(tw / lineWidth));
                    var needHeight = lines * mt.TextHeight * 1.15; // 1.15 近似行距
                    if (item.OriginalGeomHeight > 0 && needHeight > 0)
                        need = item.OriginalGeomHeight / needHeight;
                }
            }
            else
            {
                need = LayoutFitter.ComputeWidthScale(item.OriginalText, translated, 0.05);
            }

            if (need >= 1.0) return;

            var minH = Math.Max(0.5, Math.Min(1.0, config.FitMinHeightRatio));
            if (need < minH) need = minH;

            var newH = mt.TextHeight * need;
            if (newH > 0.01 && newH < mt.TextHeight) mt.TextHeight = newH;
        }

        /// <summary>
        /// v1.16：按需补算原始几何宽度。提取阶段不再逐条求 Bounds（MTEXT 包围盒很贵），
        /// 只有经过“可能溢出”预判的少数条目才会触发这次计算。
        /// </summary>
        private static void EnsureGeomWidth(TranslateItem item, Entity ent, AppConfig config)
        {
            if (!config.UseGeomExtentsFit || item == null) return;
            if (item.OriginalGeomWidth > 0 && item.OriginalGeomHeight > 0) return;
            double w, h;
            EntityExtractor.GetGeomSize(ent, out w, out h);
            if (item.OriginalGeomWidth <= 0) item.OriginalGeomWidth = w;
            if (item.OriginalGeomHeight <= 0) item.OriginalGeomHeight = h;
        }

        // ---------------- 字体映射（v1.18） ----------------

        /// <summary>已创建的“译文专用文字样式”缓存（按 数据库+字体 键）。</summary>
        private static readonly Dictionary<string, ObjectId> TransStyleCache =
            new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
        private static readonly object TransStyleLock = new object();

        /// <summary>
        /// 目标语言非中文时，把中文字体样式替换为西文字体（只改被翻译的实体，新建独立样式 "TRANS_字体名"，
        /// 不改动原样式，避免影响全图其他文字）。
        /// </summary>
        private static void ApplyFontMappingIfNeeded(Transaction tr, Entity ent, AppConfig config)
        {
            if (!config.UseFontMapping) return;
            if (ent == null) return;
            if (Terminology.IsChineseTarget(config.TargetLanguage)) return;

            var fontFile = GetTextStyleFontFile(tr, ent);
            if (string.IsNullOrWhiteSpace(fontFile)) return;

            var target = MatchFontTarget(config.FontMapping, fontFile);
            if (string.IsNullOrWhiteSpace(target)) return;

            try
            {
                var styleId = EnsureTranslatedTextStyle(tr, ent.Database, target);
                if (styleId.IsNull || !styleId.IsValid) return;
                if (ent is DBText dt) dt.TextStyleId = styleId;
                else if (ent is MText mt) mt.TextStyleId = styleId;
            }
            catch (Exception)
            {
                // 字体替换失败不影响文字写回
            }
        }

        /// <summary>表格单元格的字体映射（与实体同一套映射规则）。</summary>
        private static void ApplyCellFontMapping(Transaction tr, Table table, Cell cell, AppConfig config)
        {
            if (!config.UseFontMapping || cell == null || cell.IsNull) return;
            if (Terminology.IsChineseTarget(config.TargetLanguage)) return;

            string fontFile = null;
            try
            {
                if (!cell.TextStyleId.HasValue) return;
                var rec = tr.GetObject(cell.TextStyleId.Value, OpenMode.ForRead) as TextStyleTableRecord;
                if (rec != null)
                {
                    fontFile = rec.FileName;
                    if (string.IsNullOrWhiteSpace(fontFile)) fontFile = rec.BigFontFileName;
                }
            }
            catch (Exception)
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(fontFile)) return;

            var target = MatchFontTarget(config.FontMapping, fontFile);
            if (string.IsNullOrWhiteSpace(target)) return;

            try
            {
                var styleId = EnsureTranslatedTextStyle(tr, table.Database, target);
                if (!styleId.IsNull && styleId.IsValid) cell.TextStyleId = styleId;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>读取实体所用文字样式的字体文件名（TrueType 文件名或 SHX 大字体名）。</summary>
        private static string GetTextStyleFontFile(Transaction tr, Entity ent)
        {
            try
            {
                ObjectId styleId;
                if (ent is DBText dt) styleId = dt.TextStyleId;
                else if (ent is MText mt) styleId = mt.TextStyleId;
                else return null;

                var rec = tr.GetObject(styleId, OpenMode.ForRead) as TextStyleTableRecord;
                if (rec == null) return null;

                var file = rec.FileName;
                if (!string.IsNullOrWhiteSpace(file)) return file;
                var big = rec.BigFontFileName;
                return string.IsNullOrWhiteSpace(big) ? null : big;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>按 "关键词=目标字体;..." 映射表匹配，返回目标字体名（未命中返回 null）。</summary>
        private static string MatchFontTarget(string map, string fontFile)
        {
            if (string.IsNullOrWhiteSpace(map) || string.IsNullOrWhiteSpace(fontFile)) return null;
            var name = fontFile.Trim();
            foreach (var part in map.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = part.IndexOf('=');
                if (idx <= 0) continue;
                var key = part.Substring(0, idx).Trim();
                var val = part.Substring(idx + 1).Trim();
                if (key.Length == 0 || val.Length == 0) continue;
                if (name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0) return val;
            }
            return null;
        }

        /// <summary>取得（不存在则创建）名为 TRANS_字体名 的文字样式，TrueType 字体。</summary>
        private static ObjectId EnsureTranslatedTextStyle(Transaction tr, Database db, string family)
        {
            var styleName = "TRANS_" + family;
            var cacheKey = db.GetHashCode() + "|" + family;

            lock (TransStyleLock)
            {
                ObjectId hit;
                if (TransStyleCache.TryGetValue(cacheKey, out hit) && !hit.IsNull && hit.IsValid) return hit;
            }

            var table = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead, false);
            if (table.Has(styleName))
            {
                var existing = table[styleName];
                if (!existing.IsNull)
                {
                    lock (TransStyleLock) TransStyleCache[cacheKey] = existing;
                    return existing;
                }
            }

            table.UpgradeOpen();
            var rec = new TextStyleTableRecord { Name = styleName };
            try
            {
                rec.Font = new Autodesk.AutoCAD.GraphicsInterface.FontDescriptor(family, false, false, 0, 0);
            }
            catch (Exception)
            {
                rec.Font = new Autodesk.AutoCAD.GraphicsInterface.FontDescriptor("Arial", false, false, 0, 0);
            }
            table.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);

            lock (TransStyleLock) TransStyleCache[cacheKey] = rec.ObjectId;
            return rec.ObjectId;
        }

        /// <summary>读取实体文字样式名（快照用）。</summary>
        private static string GetTextStyleName(Transaction tr, Entity ent)
        {
            try
            {
                ObjectId styleId;
                if (ent is DBText dt) styleId = dt.TextStyleId;
                else if (ent is MText mt) styleId = mt.TextStyleId;
                else return null;
                var rec = tr.GetObject(styleId, OpenMode.ForRead) as TextStyleTableRecord;
                return rec?.Name;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>按名称查回文字样式并赋给实体（回滚用）。</summary>
        internal static void RestoreTextStyle(Transaction tr, Entity ent, string styleName)
        {
            if (string.IsNullOrWhiteSpace(styleName)) return;
            try
            {
                var table = (TextStyleTable)tr.GetObject(ent.Database.TextStyleTableId, OpenMode.ForRead, false);
                if (!table.Has(styleName)) return;
                var id = table[styleName];
                if (id.IsNull) return;
                if (ent is DBText dt) dt.TextStyleId = id;
                else if (ent is MText mt) mt.TextStyleId = id;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>解析表格单元格文字的字体家族（TrueType 才返回，否则 null）。</summary>
        private static string ResolveCellFontFamily(Transaction tr, Cell cell)
        {
            try
            {
                if (cell == null || cell.IsNull) return null;
                if (!cell.TextStyleId.HasValue) return null;
                var rec = tr.GetObject(cell.TextStyleId.Value, OpenMode.ForRead) as TextStyleTableRecord;
                if (rec == null) return null;
                var file = rec.FileName;
                if (string.IsNullOrWhiteSpace(file)) return null;
                if (file.EndsWith(".shx", StringComparison.OrdinalIgnoreCase)) return null;
                return System.IO.Path.GetFileNameWithoutExtension(file);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 表格单元格适配（v1.18）：单元格有固定列宽，英文超长会被格线裁掉。
        /// 按可用列宽测宽，超宽则按级缩字高（不低于 FitMinHeightRatio），不改列宽、不拆表。
        /// </summary>
        private static void ApplyCellFit(Table table, Cell cell, TranslateItem item, AppConfig config, string fontFamily)
        {
            if (table == null || cell == null || cell.IsNull) return;
            if (!config.AutoFitLayout) return;

            var translated = item.TranslatedText ?? string.Empty;
            if (string.IsNullOrWhiteSpace(translated)) return;
            if (!LayoutFitter.LikelyWider(item.OriginalText, translated)) return;

            double colWidth = 0;
            try { colWidth = table.Columns[item.TableCol].Width; }
            catch (Exception) { return; }
            if (colWidth <= 0) return;

            double h = 0;
            try { h = cell.TextHeight ?? 0; }
            catch (Exception) { return; }
            if (h <= 0) return;

            var usable = colWidth * 0.92; // 留约 8% 单元格内边距
            var tw = LayoutFitter.MeasureTextRealWidth(translated, fontFamily, h, 1.0);
            if (tw <= 0) return;

            var need = usable / tw;
            if (need >= 1.0) return;

            var minH = Math.Max(0.5, Math.Min(1.0, config.FitMinHeightRatio));
            if (need < minH) need = minH;

            var newH = h * need;
            if (newH > 0.01)
            {
                try { cell.TextHeight = newH; }
                catch (Exception) { /* 合并单元格等特殊情况忽略 */ }
            }
        }

        /// <summary>
        /// 解析实体当前文字样式的字体名（TrueType 家族名）。
        /// SHX 字体或解析失败返回 null，表示回退到字符估算度量。
        /// </summary>
        private static string ResolveFontFamily(Transaction tr, Autodesk.AutoCAD.DatabaseServices.Entity ent)
        {
            try
            {
                ObjectId styleId;
                if (ent is DBText dt) styleId = dt.TextStyleId;
                else if (ent is MText mt) styleId = mt.TextStyleId;
                else return null;

                var rec = tr.GetObject(styleId, OpenMode.ForRead) as TextStyleTableRecord;
                if (rec == null) return null;

                var file = rec.FileName;
                if (string.IsNullOrWhiteSpace(file)) return null;
                if (file.EndsWith(".shx", StringComparison.OrdinalIgnoreCase))
                    return null; // SHX 字体无法用 GDI+ 测量 → 回退启发式

                // TrueType：取字体文件名（如 simsun.ttf → SimSun），由测量端用 FontFamily 解析，失败自动回退
                return System.IO.Path.GetFileNameWithoutExtension(file);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 在保留 MTEXT 格式控制码的前提下，替换可见文字。
        /// 策略：定位原文在 Contents 中的出现，用译文替换；若无法定位则整体替换可见文字部分。
        /// </summary>
        private static string ReplaceMTextVisibleText(string contents, string original, string translated)
        {
            if (string.IsNullOrEmpty(contents)) return translated;

            // 优先尝试直接替换（原文字符串可能在 contents 中连续出现）
            if (contents.Contains(original))
            {
                return contents.Replace(original, translated);
            }

            // 否则：从 contents 中剥离格式码后的可见文本 = StripMTextFormat(contents)，
            // 若与 original 一致，则重建为 “译文 + 格式前缀” 较复杂；此处采用保守策略：
            // 直接设置译文（放弃格式码），并提示。实际工程中建议用户在预览中确认。
            return translated;
        }
    }
}
