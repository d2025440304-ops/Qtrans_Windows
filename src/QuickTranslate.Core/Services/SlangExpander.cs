using System.Text;

namespace QuickTranslate.Core.Services;

/// <summary>
/// 英文口语缩写展开（单遍词边界扫描，零网络开销）。
/// 完整对齐 macOS SlangExpander（3 条双词短语 + 40 条单词映射）。
/// </summary>
public sealed class SlangExpander
{
    private static readonly Dictionary<string, string> WordTable = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gotta"] = "got to",
        ["gonna"] = "going to",
        ["wanna"] = "want to",
        ["gimme"] = "give me",
        ["lemme"] = "let me",
        ["kinda"] = "kind of",
        ["sorta"] = "sort of",
        ["dunno"] = "don't know",
        ["ttyl"] = "talk to you later",
        ["rofl"] = "rolling on the floor laughing",
        ["idk"] = "I don't know",
        ["imo"] = "in my opinion",
        ["tbh"] = "to be honest",
        ["btw"] = "by the way",
        ["brb"] = "be right back",
        ["gtg"] = "got to go",
        ["omg"] = "oh my god",
        ["smh"] = "shaking my head",
        ["nvm"] = "never mind",
        ["afk"] = "away from keyboard",
        ["fyi"] = "for your information",
        ["omw"] = "on my way",
        ["ppl"] = "people",
        ["ikr"] = "I know, right",
        ["thx"] = "thanks",
        ["pls"] = "please",
        ["plz"] = "please",
        ["cuz"] = "because",
        ["bc"] = "because",
        ["tho"] = "though",
        ["lol"] = "laugh out loud",
        ["ur"] = "you're",
        ["im"] = "I'm",
        ["rn"] = "right now",
        ["jk"] = "just kidding",
        ["ty"] = "thank you",
        ["np"] = "no problem",
        ["yw"] = "you're welcome",
        ["r"] = "are",
        ["u"] = "you",
    };

    private static readonly (string First, string Second, string Expansion)[] PhraseTable =
    [
        ("thx", "u", "thank you"),
        ("thx", "you", "thank you"),
        ("thank", "u", "thank you"),
    ];

    private readonly record struct Piece(bool IsToken, string Text);

    public string Expand(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var pieces = Tokenize(text);
        var sb = new StringBuilder(text.Length);
        var i = 0;

        while (i < pieces.Count)
        {
            if (pieces[i].IsToken &&
                i + 2 < pieces.Count &&
                !pieces[i + 1].IsToken &&
                IsSpacesOrTabsOnly(pieces[i + 1].Text) &&
                pieces[i + 2].IsToken)
            {
                var first = pieces[i].Text;
                var second = pieces[i + 2].Text;
                var matchedPhrase = MatchPhrase(first, second);
                if (matchedPhrase is not null)
                {
                    sb.Append(matchedPhrase);
                    i += 3;
                    continue;
                }
            }

            var current = pieces[i];
            if (current.IsToken && WordTable.TryGetValue(current.Text, out var expansion))
            {
                sb.Append(expansion);
            }
            else
            {
                sb.Append(current.Text);
            }

            i++;
        }

        return sb.ToString();
    }

    private static List<Piece> Tokenize(string text)
    {
        var pieces = new List<Piece>();
        var current = new StringBuilder();
        bool? inToken = null;

        void Flush()
        {
            if (current.Length > 0 && inToken.HasValue)
            {
                pieces.Add(new Piece(inToken.Value, current.ToString()));
                current.Clear();
            }
        }

        foreach (var ch in text)
        {
            var isTokenChar = char.IsLetterOrDigit(ch);
            if (inToken != isTokenChar)
            {
                Flush();
                inToken = isTokenChar;
            }

            current.Append(ch);
        }

        Flush();
        return pieces;
    }

    private static bool IsSpacesOrTabsOnly(string separator)
    {
        foreach (var ch in separator)
        {
            if (ch != ' ' && ch != '\t')
            {
                return false;
            }
        }

        return separator.Length > 0;
    }

    private static string? MatchPhrase(string first, string second)
    {
        foreach (var entry in PhraseTable)
        {
            if (string.Equals(first, entry.First, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(second, entry.Second, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Expansion;
            }
        }

        return null;
    }
}
