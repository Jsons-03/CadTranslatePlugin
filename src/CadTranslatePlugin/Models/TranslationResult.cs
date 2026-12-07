namespace CadTranslatePlugin.Models
{
    /// <summary>
    /// 一次完整翻译任务的统计结果，用于报告与进度展示。
    /// </summary>
    public sealed class TranslationResult
    {
        /// <summary>提取的待翻译项总数</summary>
        public int TotalItems { get; set; }

        /// <summary>跳过项数（纯数字/符号/被过滤）</summary>
        public int Skipped { get; set; }

        /// <summary>成功翻译并回写项数</summary>
        public int Succeeded { get; set; }

        /// <summary>失败项数</summary>
        public int Failed { get; set; }

        /// <summary>实际调用 API 的批次</summary>
        public int Batches { get; set; }

        /// <summary>缓存命中条数（D2）</summary>
        public int FromCache { get; set; }
    }
}
