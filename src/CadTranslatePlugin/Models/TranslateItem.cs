using System;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadTranslatePlugin.Models
{
    /// <summary>
    /// 待翻译的实体类型。用于决定提取方式与回写策略。
    /// </summary>
    public enum TranslateTargetKind
    {
        /// <summary>单行文字 TEXT</summary>
        Text,
        /// <summary>多行文字 MTEXT</summary>
        MText,
        /// <summary>尺寸标注 DIMENSION 中的附加文字</summary>
        Dimension,
        /// <summary>块引用中的属性 Attribute（图框/标题栏/图例）</summary>
        Attribute,
        /// <summary>表格 TABLE 单元格</summary>
        TableCell
    }

    /// <summary>
    /// 一条待翻译的文本项，包含来源实体定位信息，用于翻译后精准回写。
    /// </summary>
    public sealed class TranslateItem
    {
        public TranslateItem(ObjectId id, TranslateTargetKind kind, string text)
        {
            ObjectId = id;
            Kind = kind;
            OriginalText = text ?? string.Empty;
        }

        /// <summary>来源实体的 ObjectId（唯一定位）</summary>
        public ObjectId ObjectId { get; }

        /// <summary>实体类型</summary>
        public TranslateTargetKind Kind { get; }

        /// <summary>原文（待翻译文本）</summary>
        public string OriginalText { get; set; }

        /// <summary>译文（翻译后写入）</summary>
        public string TranslatedText { get; set; }

        /// <summary>翻译是否成功</summary>
        public bool Succeeded { get; set; }

        /// <summary>失败原因（失败时填写）</summary>
        public string ErrorMessage { get; set; }

        /// <summary>块引用的 ObjectId（仅 Attribute 类型有效）</summary>
        public ObjectId OwnerBlockId { get; set; }

        /// <summary>属性 Tag（仅 Attribute 类型有效）</summary>
        public string AttributeTag { get; set; }

        /// <summary>表格行号（仅 TableCell 有效）</summary>
        public int TableRow { get; set; } = -1;

        /// <summary>表格列号（仅 TableCell 有效）</summary>
        public int TableCol { get; set; } = -1;

        /// <summary>用户/程序是否跳过该条（例如纯数字）</summary>
        public bool Skipped { get; set; }

        /// <summary>是否来自“增量翻译”记录（v1.19）：已译过，本次直接跳过。</summary>
        public bool FromIncremental { get; set; }

        /// <summary>原文实体的几何显示宽度（B1 精确适配用；用实体真实包围盒测量，0 表示未测得）</summary>
        public double OriginalGeomWidth { get; set; }

        /// <summary>原文实体的几何显示高度（v1.17 多行文字换行/缩排用；0 表示未测得）</summary>
        public double OriginalGeomHeight { get; set; }

        /// <summary>尺寸标注结构（尺寸细节保护用）：保存 &lt;&gt;/公差/单位等受保护片段与可翻译片段，回写时按结构拼回。</summary>
        public DimensionOverride DimensionOverride { get; set; }

        /// <summary>回写前的原文几何状态快照（C3 回滚用）：记录字宽因子/字高等，用于一键还原。</summary>
        public OriginalGeometryState OriginalGeometry { get; set; }

        /// <summary>缓存命中标记（D2）：true 表示译文来自本地缓存而非调用 API。</summary>
        public bool FromCache { get; set; }

        /// <summary>
        /// 上下文分组（A1）：用于按语义上下文把相关文本成组送模型，提升术语与语境一致性。
        /// 例如：标题栏、图框-[块名]、图层-[图层名]、表格-[表格名]。
        /// 空表示无上下文分组。
        /// </summary>
        public string ContextGroup { get; set; }
    }

    /// <summary>
    /// 回写前的实体原始几何快照，用于“撤销上次翻译”时还原排版参数。
    /// 仅记录需要随翻译可能变化的属性；未涉及的类型字段保持默认。
    /// </summary>
    public sealed class OriginalGeometryState
    {
        /// <summary>DBText/Attribute 原字宽因子（WidthFactor）</summary>
        public double? WidthFactor { get; set; }

        /// <summary>MTEXT 原字高（TextHeight）</summary>
        public double? TextHeight { get; set; }

        /// <summary>DBText 原字高（Height）</summary>
        public double? Height { get; set; }

        /// <summary>尺寸/表格原覆盖文字</summary>
        public string OriginalText { get; set; }

        /// <summary>原文字样式名（v1.18 字体映射回滚用）</summary>
        public string TextStyleName { get; set; }
    }
}
