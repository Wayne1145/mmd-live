using System.Text;

namespace MmdLive;

// MMD models name their bones and morphs in Japanese. The console shows the standard ones in
// Chinese. Bindings and lookups keep using the original names, and custom names stay as they are.
internal static class ChineseNames
{
    static readonly Dictionary<string, string> Whole = new()
    {
        ["全ての親"] = "总控",
        ["センター"] = "重心",
        ["グルーブ"] = "律动",
        ["腰"] = "腰",
        ["上半身"] = "上半身",
        ["上半身2"] = "上半身2",
        ["上半身3"] = "上半身3",
        ["下半身"] = "下半身",
        ["首"] = "脖子",
        ["頭"] = "头",
        ["両目"] = "双眼",
        ["まばたき"] = "眨眼",
        ["瞬き"] = "眨眼",
        ["まばたき左"] = "闭左眼",
        ["まばたき右"] = "闭右眼",
        ["笑い"] = "笑眼",
        ["ウィンク"] = "闭左眼（笑）",
        ["ウィンク左"] = "闭左眼（笑）",
        ["ウィンク右"] = "闭右眼（笑）",
        ["ウィンク2"] = "闭左眼",
        ["ウィンク2右"] = "闭右眼",
        ["あ"] = "口型 啊",
        ["い"] = "口型 衣",
        ["う"] = "口型 乌",
        ["え"] = "口型 诶",
        ["お"] = "口型 哦",
        ["にやり"] = "微笑",
        ["口角上げ"] = "嘴角上扬",
        ["口角下げ"] = "嘴角下垂",
        ["上"] = "眉毛上扬",
        ["下"] = "眉毛下压",
        ["怒り"] = "生气",
        ["困る"] = "为难",
        ["真面目"] = "认真",
        ["びっくり"] = "惊讶",
        ["じと目"] = "眯眼",
    };

    static readonly Dictionary<string, string> Sided = new()
    {
        ["目"] = "眼",
        ["肩"] = "肩",
        ["肩P"] = "肩（父）",
        ["肩C"] = "肩（抵消）",
        ["腕"] = "上臂",
        ["腕捩"] = "上臂扭转",
        ["ひじ"] = "手肘",
        ["肘"] = "手肘",
        ["手捩"] = "前臂扭转",
        ["手首"] = "手腕",
        ["足"] = "大腿",
        ["ひざ"] = "膝盖",
        ["膝"] = "膝盖",
        ["足首"] = "脚踝",
        ["つま先"] = "脚尖",
        ["足先EX"] = "脚尖EX",
        ["足D"] = "大腿D",
        ["ひざD"] = "膝盖D",
        ["足首D"] = "脚踝D",
        ["足IK"] = "腿部IK",
        ["足IK親"] = "腿部IK（父）",
        ["つま先IK"] = "脚尖IK",
        ["ダミー"] = "手持点",
    };

    static readonly (string Japanese, string Chinese)[] Fingers =
    [
        ("親指", "拇指"),
        ("人差指", "食指"),
        ("人指", "食指"),
        ("中指", "中指"),
        ("薬指", "无名指"),
        ("小指", "小指"),
    ];

    public static string Of(string name)
    {
        string key = name.Normalize(NormalizationForm.FormKC).Trim();
        if (Whole.TryGetValue(key, out var whole))
            return whole;
        if (key.Length < 2 || key[0] is not ('左' or '右'))
            return name;
        string side = key[..1],
            part = key[1..];
        if (Sided.TryGetValue(part, out var sided))
            return side + sided;
        foreach (var (japanese, chinese) in Fingers)
            if (
                part.StartsWith(japanese, StringComparison.Ordinal)
                && part.Length == japanese.Length + 1
                && part[^1] is >= '0' and <= '9'
            )
                // MMD counts thumb segments from 0 and the other fingers from 1.
                return side + chinese + (part[^1] - '0' + (japanese == "親指" ? 1 : 0));
        return name;
    }

    // For a list to choose from. Names that would look the same also show the original.
    public static List<KeyValuePair<string, string>> Choices(IEnumerable<string> names)
    {
        var all = names.Distinct().Order().ToArray();
        var repeated = all.GroupBy(Of).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return all.Select(n =>
            {
                string shown = Of(n);
                return KeyValuePair.Create(
                    repeated.Contains(shown) && shown != n ? $"{shown}（{n}）" : shown,
                    n
                );
            })
            .ToList();
    }
}
