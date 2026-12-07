using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CadTranslatePlugin.Translation
{
    /// <summary>
    /// 翻译引擎统一接口。支持 DeepSeek（大模型，术语提示词）与 百度翻译（机器翻译，专业领域）。
    /// 无论哪种引擎，上层都会对译文做"后置强制替换"，保证内置术语库术语 100% 命中。
    /// </summary>
    public interface ITranslationEngine : IDisposable
    {
        /// <summary>
        /// 批量翻译一组文本，返回 原文(原样) → 译文 的映射。
        /// 底层自动分批、限流、失败重试；支持取消（取消时抛 OperationCanceledException）。
        /// </summary>
        /// <param name="texts">待翻译文本（去重由上层保证）</param>
        /// <param name="progress">进度回调</param>
        /// <param name="token">取消令牌</param>
        /// <param name="contextGroup">A1 上下文分组名（DeepSeek 用于提示词，百度忽略）</param>
        Task<Dictionary<string, string>> TranslateAsync(
            IList<string> texts, IProgress<string> progress, CancellationToken token, string contextGroup = null);
    }
}
