using QuickTranslate.Core.Models;

namespace QuickTranslate.Core.Services;

/// <summary>
/// 可选的本地词典增强扩展点（如后续接入离线 ECDICT 精简词库）。
/// </summary>
public interface ILocalDictionaryEnricher
{
    DictionaryEntry? Enrich(string word, DictionaryEntry? onlineEntry);
}
