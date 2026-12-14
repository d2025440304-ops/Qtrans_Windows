using System.Collections.Frozen;
using System.Text;

namespace QuickTranslate.Core.Services;

public interface ILanguageDetector
{
    string? Detect(string text);
}

/// <summary>
/// 离线零延迟 11 语种检测器（替代 macOS NLLanguageRecognizer）。
/// 1) 非拉丁脚本直接判定（假名→ja、谚文→ko、西里尔→ru、繁简特征字→zh-TW/zh-CN）；
/// 2) 拉丁语系基于变音符号 + 高频停用词 + 轻量静态 6 语种 Trigram 权重表区分 en/fr/de/es/it/pt。
/// </summary>
public sealed class OfflineLanguageDetector : ILanguageDetector
{
    private const int DiacriticWeight = 30;
    private const int StopwordWeight = 40;

    // 仅收录繁简字形差异明确的高频特征字（排除两岸共用的“面”“系”等字）。
    private static readonly FrozenSet<char> TraditionalMarkers =
        "體繁國語學會機關開門問時間點線說請謝對錯這裏裡邊發現實體憶記憶數據庫網絡為個們來電腦軟進還與測試譯設統資訊專處後"
            .ToFrozenSet();

    private static readonly FrozenSet<char> SimplifiedMarkers =
        "这为个们来时间点线说请谢对错里边发现实体记忆数据库网络电软进还与测试译设统资讯专处后"
            .ToFrozenSet();

    private sealed record LatinProfile(
        string Code,
        FrozenSet<char> Diacritics,
        FrozenSet<string> Stopwords,
        FrozenDictionary<ulong, int> Trigrams);

    private static readonly LatinProfile[] LatinProfiles =
    [
        new(
            "fr",
            new[] { 'é', 'è', 'ê', 'ë', 'à', 'â', 'ç', 'î', 'ï', 'ô', 'ù', 'û', 'œ' }.ToFrozenSet(),
            new[]
            {
                "le", "la", "les", "de", "des", "du", "un", "une", "et", "est", "vous", "nous",
                "il", "je", "tu", "suis", "mon", "ton", "son", "ami", "fait", "froid", "bien",
                "merci", "oui", "non", "salut", "comment", "pour", "avec", "dans", "pas",
                "aujourd", "hui", "cette", "bonjour", "tout", "monde", "très", "tres"
            }.ToFrozenSet(StringComparer.Ordinal),
            BuildTrigrams(
            [
                (" le", 3), ("le ", 2), (" la", 2), (" de", 2), ("de ", 2), ("es ", 2), ("ent", 2),
                ("ion", 2), ("tio", 3), ("que", 3), ("qu ", 2), (" qu", 3), ("pou", 3), ("our", 3),
                ("ur ", 2), ("par", 2), ("ave", 2), ("vec", 3), ("ec ", 2), ("dan", 2), ("ans", 3),
                ("ns ", 2), ("est", 2), ("st ", 2), ("ais", 3), ("ait", 3), ("it ", 2), ("aux", 4),
                ("ux ", 3), ("eau", 4), ("au ", 3), ("ez ", 4), ("vou", 4), ("ous", 3), ("nou", 3),
                ("bon", 3), ("onj", 4), ("njo", 4), ("jou", 3), ("tou", 2), ("out", 2), ("ut ", 2),
                ("mon", 2), ("ond", 2), ("nde", 2), ("ati", 2), ("oir", 3), ("ire", 2), ("eur", 3),
                ("eux", 3), ("che", 2), ("log", 2), ("ogi", 3), ("gic", 3), ("ici", 2), ("cie", 2),
                ("iel", 3), ("ord", 2), ("rdi", 3), ("din", 2), ("ina", 2), ("nat", 2), ("ate", 2),
                ("teu", 4), ("mat", 2), ("fai", 3), ("fro", 3), ("roi", 3), ("oid", 3), ("sui", 4),
                ("uis", 3), ("ami", 2)
            ])),
        new(
            "de",
            new[] { 'ä', 'ö', 'ü', 'ß' }.ToFrozenSet(),
            new[]
            {
                "der", "die", "das", "und", "ist", "ein", "eine", "wie", "nicht", "mit", "für", "auf",
                "den", "dem", "sich", "ich", "sie", "wir", "geht", "gut", "funktioniert", "heute",
                "hallo", "guten", "morgen", "danke", "bitte"
            }.ToFrozenSet(StringComparer.Ordinal),
            BuildTrigrams(
            [
                ("der", 3), ("er ", 3), ("die", 3), ("ie ", 3), ("das", 3), ("as ", 2), ("und", 4),
                ("nd ", 2), ("ich", 4), ("ch ", 3), ("sch", 4), ("ein", 4), ("ine", 2), ("ung", 4),
                ("ng ", 2), ("gen", 3), ("en ", 3), ("cht", 4), ("ach", 3), ("lic", 3), ("hei", 4),
                ("eit", 4), ("it ", 2), ("mit", 3), ("auf", 3), ("uf ", 2), ("den", 2), ("dem", 3),
                ("von", 3), ("vor", 2), ("wir", 3), ("wie", 3), ("gut", 3), ("ute", 2), ("ten", 2),
                ("mor", 2), ("org", 2), ("rge", 2), ("geh", 4), ("eht", 4), ("ht ", 3), ("kt ", 2),
                ("kti", 2), ("oni", 2), ("ier", 2), ("ert", 2), ("twi", 4), ("wic", 4), ("ick", 3),
                ("klu", 4), ("lun", 3), ("umg", 4), ("mge", 3), ("geb", 3), ("ebu", 3), ("bun", 3),
                ("run", 2)
            ])),
        new(
            "es",
            new[] { 'ñ', '¿', '¡', 'á', 'í', 'ó', 'ú' }.ToFrozenSet(),
            new[]
            {
                "el", "la", "los", "las", "de", "del", "en", "es", "que", "por", "para", "con",
                "una", "como", "cómo", "hola", "esto", "hoy", "funciona", "muy", "gracias",
                "tengo", "tiempo", "bueno", "buenos", "dias", "amigo", "todo", "bien"
            }.ToFrozenSet(StringComparer.Ordinal),
            BuildTrigrams(
            [
                (" el", 2), ("el ", 2), (" la", 2), (" de", 2), ("los", 3), ("os ", 3), ("las", 3),
                ("as ", 2), ("que", 3), ("ue ", 2), ("qu ", 2), (" qu", 3), ("por", 3), ("par", 2),
                ("ara", 3), ("ra ", 2), ("con", 2), ("una", 3), ("na ", 2), ("ión", 4), ("cio", 3),
                ("aci", 2), ("ado", 3), ("do ", 2), ("ida", 2), ("dad", 3), ("ad ", 2), ("est", 2),
                ("sta", 2), ("tas", 2), ("hol", 3), ("ola", 3), ("ami", 2), ("mig", 3), ("igo", 3),
                ("go ", 2), ("com", 2), ("mpu", 3), ("put", 2), ("uta", 2), ("tad", 2), ("dor", 3),
                ("ora", 2), ("sof", 2), ("oft", 2), ("ftw", 2), ("twa", 2), ("war", 2), ("are", 2),
                ("muy", 4), ("bue", 3), ("uen", 2), ("eno", 2), ("gra", 2), ("rac", 2), ("cia", 2),
                ("ias", 3), ("esp", 2), ("ñol", 4), ("ten", 2), ("eng", 3), ("ngo", 3), ("tie", 3),
                ("iem", 3), ("emp", 3), ("mpo", 3)
            ])),
        new(
            "it",
            new[] { 'à', 'è', 'é', 'ì', 'ò', 'ù' }.ToFrozenSet(),
            new[]
            {
                "il", "lo", "la", "gli", "le", "di", "del", "che", "è", "per", "con", "non",
                "come", "ciao", "questo", "oggi", "funziona", "sono", "buongiorno", "tutti",
                "mi", "piace", "molto", "grazie", "prego", "bene", "tutto", "mio", "amico"
            }.ToFrozenSet(StringComparer.Ordinal),
            BuildTrigrams(
            [
                (" il", 3), ("il ", 2), (" lo", 2), (" la", 2), (" di", 3), ("di ", 3), ("del", 2),
                ("ell", 3), ("lla", 3), ("che", 4), ("he ", 2), ("per", 2), ("con", 2), ("non", 3),
                ("on ", 2), ("zia", 3), ("zio", 4), ("ion", 2), ("one", 3), ("ne ", 2), ("gli", 4),
                ("li ", 2), ("cia", 3), ("iao", 4), ("ao ", 3), ("ogg", 4), ("ggi", 4), ("gi ", 2),
                ("buo", 4), ("uon", 4), ("ono", 3), ("no ", 2), ("tut", 3), ("utt", 3), ("tti", 4),
                ("ti ", 2), ("amm", 2), ("maz", 3), ("azi", 3), ("svi", 4), ("vil", 3), ("ilu", 3),
                ("lup", 3), ("upp", 3), ("ppo", 3), ("po ", 2), ("fun", 2), ("unz", 4), ("nzi", 4),
                ("que", 2), ("ues", 2), ("sto", 2), ("ato", 2), ("ita", 2), ("ali", 2), ("pia", 3),
                ("iac", 3), ("ace", 2), ("mol", 3), ("olt", 3), ("lto", 3)
            ])),
        new(
            "pt",
            new[] { 'ã', 'õ', 'ç', 'á', 'à', 'â', 'ê', 'é', 'í', 'ó', 'ô', 'ú' }.ToFrozenSet(),
            new[]
            {
                "de", "da", "em", "na", "é", "que", "para", "com", "não", "nao",
                "como", "olá", "ola", "você", "voce", "isso", "hoje", "funciona", "muito",
                "obrigado", "obrigada", "bom", "dia", "tudo", "bem", "boa", "noite", "tarde"
            }.ToFrozenSet(StringComparer.Ordinal),
            BuildTrigrams(
            [
                ("os ", 3), (" de", 2), (" do", 2), ("do ", 2), (" da", 3),
                ("da ", 2), (" em", 3), ("em ", 3), (" na", 2), ("que", 3), ("par", 2),
                ("ara", 3), ("com", 3), ("om ", 3), ("não", 4), ("ão ", 4), ("ção", 4), ("açã", 4),
                ("voc", 4), ("ocê", 4), ("olá", 4), ("iss", 3), ("sso", 3), ("so ", 2), ("tud", 3),
                ("udo", 3), ("bem", 4), ("mui", 4), ("uit", 3), ("ito", 2), ("obr", 3), ("bri", 3),
                ("rig", 2), ("iga", 2), ("gad", 3), ("ado", 3), ("aju", 4), ("jud", 3), ("uda", 3),
                ("pel", 3), ("ela", 2), ("des", 2), ("ese", 2), ("sen", 2), ("env", 3), ("nvo", 4),
                ("vol", 3), ("olv", 3), ("lvi", 3), ("vim", 3), ("ime", 2), ("men", 2), ("nto", 3),
                ("mpu", 3), ("put", 2), ("uta", 2), ("tad", 2), ("dor", 3), ("cao", 4), ("ao ", 3),
                ("bom", 4), ("dia", 3)
            ])),
        new(
            "en",
            FrozenSet<char>.Empty,
            new[]
            {
                "the", "is", "are", "was", "were", "be", "to", "of", "and", "in", "that", "have", "it",
                "for", "not", "on", "with", "this", "how", "what", "does", "work", "i", "a", "an",
                "you", "u", "my", "me", "your", "we", "they", "do", "did", "can", "will", "would",
                "should", "from", "at", "by", "as", "or", "but", "if", "so", "just", "love", "like",
                "no", "thx", "thanks", "thank", "problem", "way", "idea", "well", "soon", "possible",
                "r", "awesome", "works"
            }.ToFrozenSet(StringComparer.Ordinal),
            BuildTrigrams(
            [
                (" th", 3), ("the", 4), ("he ", 3), (" an", 2), ("and", 4), ("nd ", 3), ("ing", 4),
                ("ng ", 3), ("ion", 2), ("tio", 3), ("ed ", 2), ("is ", 2), (" in", 2), ("in ", 2),
                ("of ", 3), (" of", 2), (" to", 2), ("to ", 2), ("for", 3), ("tha", 3), ("hat", 3),
                ("at ", 2), ("wit", 3), ("ith", 3), ("th ", 3), ("you", 4), ("ou ", 2), ("ght", 4),
                ("igh", 3), ("sh ", 2), ("wha", 3), ("how", 3), ("ow ", 2), ("wor", 3), ("ork", 3),
                ("hel", 3), ("llo", 3), ("cur", 2), ("enc", 3), ("ncy", 3), ("hed", 3), ("edu", 2),
                ("dul", 2), ("ler", 2), ("mem", 2), ("ory", 3), ("ry ", 2), ("man", 2), ("age", 2),
                ("gem", 2), ("eme", 2), ("ent", 2), ("nt ", 2), ("ere", 2), ("are", 3), ("re ", 2),
                ("his", 3), ("thi", 3), ("ver", 2), ("pro", 2), ("rog", 2), ("ogr", 2), ("gra", 2),
                ("ram", 2), ("amm", 2), ("mmi", 3), ("min", 2), ("com", 2), ("omp", 3), ("mpi", 3),
                ("pil", 2), ("ile", 2), ("lan", 2), ("ngu", 2), ("gua", 2), ("uag", 3), ("ge ", 2),
                ("cak", 3), ("ake", 3), ("pie", 2), ("iec", 3), ("ece", 2), ("lov", 3), ("ove", 3),
                ("run", 3), ("un ", 2), ("mma", 2), ("thx", 4), ("nk ", 3), ("nks", 3), ("way", 3),
                ("wel", 3), ("ell", 2), ("soo", 3), ("oon", 3), ("sib", 2), ("ibl", 3), ("ble", 3)
            ])),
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
        var simplifiedCount = 0;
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
                if (rune.Utf16SequenceLength == 1)
                {
                    var ch = (char)cp;
                    if (TraditionalMarkers.Contains(ch))
                    {
                        traditionalCount++;
                    }
                    else if (SimplifiedMarkers.Contains(ch))
                    {
                        simplifiedCount++;
                    }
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
            return traditionalCount > simplifiedCount ? "zh-TW" : "zh-CN";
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
        var normalizedForTrigrams = NormalizeForTrigrams(lower);

        var bestCode = "en";
        var bestScore = 0;

        foreach (var profile in LatinProfiles)
        {
            var score = 0;

            if (profile.Diacritics.Count > 0)
            {
                foreach (var ch in lower)
                {
                    if (profile.Diacritics.Contains(ch))
                    {
                        score += DiacriticWeight;
                    }
                }
            }

            foreach (var token in tokens)
            {
                if (profile.Stopwords.Contains(token))
                {
                    score += StopwordWeight;
                }
            }

            if (normalizedForTrigrams.Length >= 3)
            {
                for (var i = 0; i <= normalizedForTrigrams.Length - 3; i++)
                {
                    var key = PackTrigram(
                        normalizedForTrigrams[i],
                        normalizedForTrigrams[i + 1],
                        normalizedForTrigrams[i + 2]);
                    if (profile.Trigrams.TryGetValue(key, out var weight))
                    {
                        score += weight;
                    }
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestCode = profile.Code;
            }
        }

        return bestCode;
    }

    private static string NormalizeForTrigrams(string lower)
    {
        var sb = new StringBuilder(lower.Length + 2);
        sb.Append(' ');
        var lastWasSpace = true;

        foreach (var ch in lower)
        {
            if (char.IsLetter(ch))
            {
                sb.Append(ch);
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        if (!lastWasSpace)
        {
            sb.Append(' ');
        }

        return sb.ToString();
    }

    private static FrozenDictionary<ulong, int> BuildTrigrams((string Gram, int Weight)[] entries)
    {
        var dict = new Dictionary<ulong, int>(entries.Length);
        foreach (var (gram, weight) in entries)
        {
            dict[PackTrigram(gram[0], gram[1], gram[2])] = weight;
        }

        return dict.ToFrozenDictionary();
    }

    private static ulong PackTrigram(char a, char b, char c) =>
        ((ulong)a << 32) | ((ulong)b << 16) | c;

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
