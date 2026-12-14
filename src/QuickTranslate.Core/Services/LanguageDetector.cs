namespace QuickTranslate.Core.Services;

public interface ILanguageDetector
{
    string? Detect(string text);
}

/// <summary>
/// 离线零延迟 11 语种检测器（替代 macOS NLLanguageRecognizer）。
/// 1) 非拉丁脚本直接判定（假名→ja、谚文→ko、西里尔→ru、繁简特征字→zh-TW/zh-CN）；
/// 2) 拉丁语系基于变音符号 + 高频停用词打分区分 en/fr/de/es/it/pt。
/// </summary>
public sealed class OfflineLanguageDetector : ILanguageDetector
{
    // 仅收录高频且繁简字形差异明确的特征字，用于区分 zh-TW 与 zh-CN。
    private const string TraditionalMarkers =
        "體繁國語學會機關開門問時間點線面說請謝對錯這裏邊發現實體憶記憶數據庫網絡";

    private static readonly (string Code, char[] Diacritics, string[] Stopwords)[] LatinProfiles =
    [
        ("fr", ['é', 'è', 'ê', 'ë', 'à', 'â', 'ç', 'î', 'ï', 'ô', 'ù', 'û', 'œ'],
            ["le", "la", "les", "de", "des", "du", "un", "une", "et", "est", "vous", "nous", "comment", "pour", "avec", "dans", "pas", "aujourd", "hui", "cette"]),
        ("de", ['ä', 'ö', 'ü', 'ß'],
            ["der", "die", "das", "und", "ist", "ein", "eine", "wie", "nicht", "mit", "für", "auf", "den", "dem", "sich", "ich", "sie", "funktioniert", "heute"]),
        ("es", ['ñ', '¿', '¡', 'á', 'í', 'ó', 'ú'],
            ["el", "la", "los", "las", "de", "del", "en", "y", "es", "que", "por", "para", "con", "una", "como", "cómo", "hola", "esto", "hoy", "funciona"]),
        ("it", ['à', 'è', 'é', 'ì', 'ò', 'ù'],
            ["il", "lo", "la", "i", "gli", "le", "di", "del", "che", "e", "è", "per", "con", "non", "come", "ciao", "questo", "oggi", "funziona", "sono"]),
        ("pt", ['ã', 'õ', 'ç', 'á', 'à', 'â', 'ê', 'é', 'í', 'ó', 'ô', 'ú'],
            ["o", "a", "os", "as", "de", "do", "da", "em", "no", "na", "e", "é", "que", "para", "com", "não", "como", "olá", "você", "isso", "hoje", "funciona"]),
        ("en", [],
            ["the", "is", "are", "was", "were", "be", "to", "of", "and", "in", "that", "have", "it", "for", "not", "on", "with", "this", "how", "what", "does", "work"]),
    ];

    public string? Detect(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        var hasKana = false;
        var hasHangul = false;
        var hasCyrillic = false;
        var cjkCount = 0;
        var traditionalCount = 0;
        var latinCount = 0;

        foreach (var rune in trimmed.EnumerateRunes())
        {
            var cp = rune.Value;
            if ((cp >= 0x3040 && cp <= 0x309F) || (cp >= 0x30A0 && cp <= 0x30FF) || (cp >= 0x31F0 && cp <= 0x31FF))
            {
                hasKana = true;
            }
            else if ((cp >= 0xAC00 && cp <= 0xD7AF) || (cp >= 0x1100 && cp <= 0x11FF) || (cp >= 0x3130 && cp <= 0x318F))
            {
                hasHangul = true;
            }
            else if (cp >= 0x0400 && cp <= 0x04FF)
            {
                hasCyrillic = true;
            }
            else if (IsCjkIdeograph(cp))
            {
                cjkCount++;
                if (rune.Utf16SequenceLength == 1 && TraditionalMarkers.Contains((char)cp))
                {
                    traditionalCount++;
                }
            }
            else if ((cp >= 'A' && cp <= 'Z') || (cp >= 'a' && cp <= 'z') || (cp >= 0x00C0 && cp <= 0x024F))
            {
                latinCount++;
            }
        }

        if (hasKana)
        {
            return "ja";
        }

        if (hasHangul)
        {
            return "ko";
        }

        if (hasCyrillic)
        {
            return "ru";
        }

        if (cjkCount > 0)
        {
            return traditionalCount > 0 ? "zh-TW" : "zh-CN";
        }

        if (latinCount == 0)
        {
            return null;
        }

        return DetectLatinLanguage(trimmed);
    }

    public static bool ContainsCjk(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsCjkIdeograph(rune.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCjkIdeograph(int cp) =>
        (cp >= 0x4E00 && cp <= 0x9FFF) ||
        (cp >= 0x3400 && cp <= 0x4DBF) ||
        (cp >= 0x20000 && cp <= 0x2A6DF) ||
        (cp >= 0xF900 && cp <= 0xFAFF);

    private static string DetectLatinLanguage(string text)
    {
        var lower = text.ToLowerInvariant();
        var tokens = ExtractLowerTokens(lower);

        var bestCode = "en";
        var bestScore = 0;

        foreach (var (code, diacritics, stopwords) in LatinProfiles)
        {
            var score = 0;

            if (diacritics.Length > 0)
            {
                foreach (var ch in lower)
                {
                    if (Array.IndexOf(diacritics, ch) >= 0)
                    {
                        score += 3;
                    }
                }
            }

            foreach (var token in tokens)
            {
                if (Array.IndexOf(stopwords, token) >= 0)
                {
                    score += 4;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestCode = code;
            }
        }

        return bestCode;
    }

    private static List<string> ExtractLowerTokens(string lower)
    {
        var tokens = new List<string>();
        var start = -1;

        for (var i = 0; i < lower.Length; i++)
        {
            if (char.IsLetter(lower[i]))
            {
                if (start < 0)
                {
                    start = i;
                }
            }
            else if (start >= 0)
            {
                tokens.Add(lower[start..i]);
                start = -1;
            }
        }

        if (start >= 0)
        {
            tokens.Add(lower[start..]);
        }

        return tokens;
    }
}
