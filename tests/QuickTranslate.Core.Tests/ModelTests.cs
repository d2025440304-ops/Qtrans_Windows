using QuickTranslate.Core.Models;
using Xunit;

namespace QuickTranslate.Core.Tests;

public sealed class ModelTests
{
    [Fact]
    public void SupportedLanguages_Covers_All_11_Languages_With_Fallbacks()
    {
        Assert.Equal(11, SupportedLanguages.All.Length);
        Assert.Equal("简体中文", SupportedLanguages.GetDisplayName("zh-CN"));
        Assert.Equal("zh-TW", SupportedLanguages.Find("ZH-TW")?.Code);
        Assert.Equal("en-US", SupportedLanguages.GetVoiceLocale("en"));
        Assert.Equal("自动检测", SupportedLanguages.GetDisplayName(null));
        Assert.Equal("xx-YY", SupportedLanguages.GetDisplayName("xx-YY"));
        Assert.Equal("en-US", SupportedLanguages.GetVoiceLocale(null));
    }

    [Fact]
    public void LdfyEngineExtensions_Map_Code_DeeplType_And_DisplayName()
    {
        Assert.Equal("1", LdfyEngine.DeepL.ToCode());
        Assert.Equal("quality_optimized", LdfyEngine.DeepL.ToDeeplType());
        Assert.Equal("DeepL", LdfyEngine.DeepL.GetDisplayName());

        Assert.Equal("2", LdfyEngine.Google.ToCode());
        Assert.Null(LdfyEngine.Google.ToDeeplType());
        Assert.Equal("Google", LdfyEngine.Google.GetDisplayName());

        Assert.Equal("3", LdfyEngine.Baidu.ToCode());
        Assert.Null(LdfyEngine.Baidu.ToDeeplType());
        Assert.Equal("百度", LdfyEngine.Baidu.GetDisplayName());

        Assert.Equal("4", LdfyEngine.Youdao.ToCode());
        Assert.Null(LdfyEngine.Youdao.ToDeeplType());
        Assert.Equal("有道", LdfyEngine.Youdao.GetDisplayName());
    }

    [Fact]
    public void TranslationPreset_DisplayName_Formats_Auto_And_Explicit_Source()
    {
        var autoPreset = new TranslationPreset(Guid.NewGuid(), null, "ja");
        Assert.Equal("自动检测 → 日本語", autoPreset.DisplayName);

        var explicitPreset = new TranslationPreset(Guid.NewGuid(), "en", "zh-CN");
        Assert.Equal("English → 简体中文", explicitPreset.DisplayName);
    }

    [Fact]
    public void DictionaryEntry_IsEmpty_And_TranslationException_Message_Are_Consistent()
    {
        Assert.True(new DictionaryEntry(null, []).IsEmpty);
        Assert.True(new DictionaryEntry(string.Empty, []).IsEmpty);
        Assert.False(new DictionaryEntry("rʌn", []).IsEmpty);
        Assert.False(new DictionaryEntry(null, [new DictionarySense("动词", ["运行"])]).IsEmpty);

        Assert.Equal("翻译失败，请检查网络后重试", TranslationException.UserFacingErrorMessage);
    }
}
