using System.Text;

namespace GiveMeYourLog;

public enum PfRankDisplayMode
{
    DutyBest = 0,          // 該招募副本最佳（無紀錄顯示「本本無紀錄」）
    DutyPreferSameJob = 1, // 該招募副本優先同職（無同職則顯示該本最佳；無紀錄顯示「本本無紀錄」）
    DutyFallbackAll = 2,   // 該招募副本最佳（無紀錄補顯示「[其他] 全本最佳」）
    OverallBest = 3,       // 全副本最佳（舊版行為）
}

public sealed class EncounterMeta
{
    public string Key { get; init; } = "";
    public string RawName { get; init; } = "";
    public string Label { get; init; } = "";
    public string Category { get; init; } = "";
    public int? ZoneId { get; init; }
    public int? EncounterId { get; init; }
    public int? Difficulty { get; init; }
    public uint? ContentFinderConditionId { get; init; }
}

public sealed class PfMemberRankResult
{
    public string MatchedEncounterKey { get; init; } = "";
    public string MatchedEncounterLabel { get; init; } = "";
    public bool HasMatchedEncounter => !string.IsNullOrEmpty(MatchedEncounterKey);

    public RankingEntry? DisplayedEntry { get; init; }
    public RankingEntry? BestInEncounter { get; init; }
    public RankingEntry? SameJobInEncounter { get; init; }
    public RankingEntry? OverallBest { get; init; }
    public List<RankingEntry> AllInEncounter { get; init; } = [];

    public bool IsFallbackOtherDuty { get; init; }
    public bool IsUnmatchedDutyFallback { get; init; }
    public bool IsAltJobInEncounter { get; init; }
    public bool HasAnyRecordAnywhere { get; init; }
}

public sealed class RankingEntry
{
    public string EncounterKey { get; init; } = "";
    public string EncounterLabel { get; init; } = "";
    public string Category { get; init; } = "";
    public bool IsProg { get; init; }
    public int PhaseNumber { get; init; }
    public double FightPct { get; init; }
    public string PlayerName { get; init; } = "";
    public string Server { get; init; } = "";
    public string Job { get; init; } = "";
    public int Rank { get; set; }
    public int SampleSize { get; set; }
    public int? Pr { get; set; }
    public double? RdpsPct { get; set; }
    public double Rdps { get; init; }
    public double? Adps { get; init; }
    public double? Dps { get; init; }
    public double? GcdUptime { get; init; }
    public double? ActivePercent { get; init; }
    public double? ClearTimeSeconds { get; init; }
    public int? GcdLengthMs { get; init; }
    public double? CritPct { get; init; }
    public double? DhPct { get; init; }
    public double? PosPct { get; init; }
    public int? Potions { get; init; }
    public int? Deaths { get; init; }
    public string? ReportCode { get; init; }
    public int? FightId { get; init; }
    public string? NameWas { get; init; }
    public string? ServerWas { get; init; }
}

public sealed class MemberRow
{
    public string Name { get; init; } = "";
    public string World { get; init; } = "";
    public string CurrentJob { get; init; } = "";
    public bool IsSelf { get; init; }
    public bool IsManual { get; init; }
    public List<RankingEntry> Entries { get; init; } = [];
}

public sealed class CachedPlayer
{
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
    public string LastSeenIso { get; set; } = "";
}

public sealed class PfListingSnapshot
{
    public string Key { get; init; } = "";
    public string LeaderName { get; init; } = "";
    public string LeaderWorld { get; init; } = "";
    public ulong LeaderContentId { get; init; }
    public uint DutyId { get; init; }
    public string DutyName { get; init; } = "";
    public string Description { get; init; } = "";
    public string PfCategory { get; init; } = PfCategoryMap.None;
    public string RawCategory { get; init; } = "";
    public string ContentTypeName { get; init; } = "";
    public uint ContentTypeId { get; init; }
    public bool IsHighEndDuty { get; init; }
    public string EncounterKeyGuess { get; init; } = "";
    public int TotalSlots { get; init; }
    public int OccupiedSlots { get; init; }
    public List<ulong> OtherContentIds { get; init; } = [];
    public Dictionary<ulong, uint> MemberClassJobs { get; init; } = [];
    public List<string> JobHints { get; init; } = [];
    public bool HasDetailData { get; init; }
    public DateTime? DetailCapturedUtc { get; init; }
    public DateTime LastSeenUtc { get; init; }
}

public static class PfCategoryMap
{
    public const string All = "全部";
    public const string None = "無";
    public const string DutyRoulette = "隨機任務";
    public const string Dungeons = "迷宮挑戰";
    public const string Guildhests = "行會令";
    public const string Trials = "討伐殲滅戰";
    public const string Raids = "大型任務";
    public const string HighEndDuty = "高難度任務";
    public const string PvP = "PvP";
    public const string GoldSaucer = "金碟遊樂場";
    public const string Fate = "F.A.T.E.";
    public const string TreasureHunt = "尋寶";
    public const string TheHunt = "狩獵任務";
    public const string GatheringForays = "採集活動";
    public const string DeepDungeons = "深層迷宮";
    public const string FieldOperations = "特殊場景探索";
    public const string VariantAndCriterion = "特殊迷宮探索";

    // 完全對應遊戲內「編輯招募內容」的 16 項順序（加上首項「全部」供插件篩選）
    public static readonly string[] FilterOptions =
    [
        All,
        None,
        DutyRoulette,
        Dungeons,
        Guildhests,
        Trials,
        Raids,
        HighEndDuty,
        PvP,
        GoldSaucer,
        Fate,
        TreasureHunt,
        TheHunt,
        GatheringForays,
        DeepDungeons,
        FieldOperations,
        VariantAndCriterion,
    ];

    // 快捷切換常用分類按鈕列
    public static readonly string[] QuickOptions =
    [
        All,
        HighEndDuty,
        Raids,
        Trials,
        Dungeons,
        FieldOperations,
        VariantAndCriterion,
        TreasureHunt,
        PvP,
        None,
    ];

    public static string Resolve(
        string rawCategory,
        string contentTypeName,
        uint contentTypeId,
        bool isHighEndDuty,
        string dutyName,
        string description)
    {
        // 1. 優先依 IPartyFinderListing.Category（最貼近房主在遊戲內選的招募分類）
        if (!string.IsNullOrWhiteSpace(rawCategory))
        {
            var mapped = MapRawCategory(rawCategory);
            if (mapped != null)
            {
                // 若為 None 但有勾選 HighEndDuty 副本，歸入高難度任務
                if (mapped == None && isHighEndDuty)
                    return HighEndDuty;
                return mapped;
            }
        }

        // 2. 高難度任務優先於一般大型任務 / 討伐殲滅戰
        if (isHighEndDuty)
            return HighEndDuty;

        // 3. 依 Lumina ContentFinderCondition.ContentType 顯示名稱判斷
        if (!string.IsNullOrWhiteSpace(contentTypeName))
        {
            var ctMapped = MapContentTypeName(contentTypeName);
            if (ctMapped != null)
                return ctMapped;
        }

        // 4. 常見 ContentType RowId 後備
        var byId = contentTypeId switch
        {
            1 => DutyRoulette,
            2 => Dungeons,
            3 => Guildhests,
            4 => Trials,
            5 => Raids,
            6 => PvP,
            19 => GoldSaucer,
            21 => DeepDungeons,
            26 => FieldOperations,
            28 => HighEndDuty,
            30 => VariantAndCriterion,
            _ => null,
        };
        if (byId != null)
            return byId;

        // 5. 名稱關鍵字後備
        var text = $"{dutyName} {description}";
        if (text.Contains("絕 ", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("零式", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("幻 ", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("極 ", StringComparison.OrdinalIgnoreCase))
            return HighEndDuty;

        if (text.Contains("水晶衝突", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("紛爭前線", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PVP", StringComparison.OrdinalIgnoreCase))
            return PvP;

        if (text.Contains("F.A.T.E", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("FATE", StringComparison.OrdinalIgnoreCase))
            return Fate;

        if (text.Contains("藏寶", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("尋寶", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("G18", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("G17", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("老闆車", StringComparison.OrdinalIgnoreCase))
            return TreasureHunt;

        if (text.Contains("狩獵", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("S怪", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("A怪", StringComparison.OrdinalIgnoreCase))
            return TheHunt;

        if (text.Contains("博茲雅", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("優雷卡", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("新月島", StringComparison.OrdinalIgnoreCase))
            return FieldOperations;

        return None;
    }

    private static string? MapRawCategory(string raw)
    {
        var s = raw.Trim();
        if (s.Equals("None", StringComparison.OrdinalIgnoreCase) || s.Equals("0", StringComparison.Ordinal))
            return None;
        if (s.Contains("Roulette", StringComparison.OrdinalIgnoreCase)) return DutyRoulette;
        if (s.Contains("HighEnd", StringComparison.OrdinalIgnoreCase)) return HighEndDuty;
        if (s.Contains("DeepDungeon", StringComparison.OrdinalIgnoreCase)) return DeepDungeons;
        if (s.Contains("Variant", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("Criterion", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("VCDungeon", StringComparison.OrdinalIgnoreCase)) return VariantAndCriterion;
        if (s.Contains("Dungeon", StringComparison.OrdinalIgnoreCase)) return Dungeons;
        if (s.Contains("Guildhest", StringComparison.OrdinalIgnoreCase)) return Guildhests;
        if (s.Contains("Trial", StringComparison.OrdinalIgnoreCase)) return Trials;
        if (s.Contains("Raid", StringComparison.OrdinalIgnoreCase)) return Raids;
        if (s.Contains("PvP", StringComparison.OrdinalIgnoreCase)) return PvP;
        if (s.Contains("GoldSaucer", StringComparison.OrdinalIgnoreCase)) return GoldSaucer;
        if (s.Contains("Fate", StringComparison.OrdinalIgnoreCase)) return Fate;
        if (s.Contains("Treasure", StringComparison.OrdinalIgnoreCase)) return TreasureHunt;
        if (s.Contains("TheHunt", StringComparison.OrdinalIgnoreCase) || s.Equals("Hunt", StringComparison.OrdinalIgnoreCase)) return TheHunt;
        if (s.Contains("Gathering", StringComparison.OrdinalIgnoreCase)) return GatheringForays;
        if (s.Contains("FieldOperation", StringComparison.OrdinalIgnoreCase) || s.Contains("Special", StringComparison.OrdinalIgnoreCase)) return FieldOperations;
        return null;
    }

    private static string? MapContentTypeName(string name)
    {
        var s = name.Trim();
        if (s.Contains("隨機", StringComparison.OrdinalIgnoreCase)) return DutyRoulette;
        if (s.Contains("高難", StringComparison.OrdinalIgnoreCase)) return HighEndDuty;
        if (s.Contains("深層", StringComparison.OrdinalIgnoreCase)) return DeepDungeons;
        if (s.Contains("特殊迷宮", StringComparison.OrdinalIgnoreCase) || s.Contains("多變", StringComparison.OrdinalIgnoreCase) || s.Contains("異聞", StringComparison.OrdinalIgnoreCase)) return VariantAndCriterion;
        if (s.Contains("特殊場景", StringComparison.OrdinalIgnoreCase)) return FieldOperations;
        if (s.Contains("迷宮", StringComparison.OrdinalIgnoreCase)) return Dungeons;
        if (s.Contains("行會", StringComparison.OrdinalIgnoreCase)) return Guildhests;
        if (s.Contains("討伐", StringComparison.OrdinalIgnoreCase)) return Trials;
        if (s.Contains("大型", StringComparison.OrdinalIgnoreCase) || s.Contains("團隊", StringComparison.OrdinalIgnoreCase)) return Raids;
        if (s.Contains("PvP", StringComparison.OrdinalIgnoreCase)) return PvP;
        if (s.Contains("金碟", StringComparison.OrdinalIgnoreCase)) return GoldSaucer;
        if (s.Contains("F.A.T.E", StringComparison.OrdinalIgnoreCase) || s.Contains("FATE", StringComparison.OrdinalIgnoreCase)) return Fate;
        if (s.Contains("尋寶", StringComparison.OrdinalIgnoreCase) || s.Contains("寶物", StringComparison.OrdinalIgnoreCase)) return TreasureHunt;
        if (s.Contains("狩獵", StringComparison.OrdinalIgnoreCase)) return TheHunt;
        if (s.Contains("採集", StringComparison.OrdinalIgnoreCase)) return GatheringForays;
        return null;
    }
}

public static class EncounterMap
{
    private static readonly (string Keyword, string Key, string Label, string Category)[] Rules =
    [
        ("光暗未來", "ultimate_futures_rewritten", "絕 伊甸", "絕境戰"),
        ("伊甸", "ultimate_futures_rewritten", "絕 伊甸", "絕境戰"),
        ("龍詩", "ultimate_dragonsong", "絕 龍詩戰爭", "絕境戰"),
        ("歐米茄", "ultimate_omega", "絕 歐米茄", "絕境戰"),
        ("巴哈", "ultimate_bahamut", "絕 巴哈姆特", "絕境戰"),
        ("亞歷山大", "ultimate_alexander", "絕 亞歷山大", "絕境戰"),
        ("究極神兵", "ultimate_ultima_weapon", "絕 究極神兵", "絕境戰"),
        ("究極武器", "ultimate_ultima_weapon", "絕 究極神兵", "絕境戰"),
        ("次重量級4", "savage_m8s", "零式 M8S", "零式"),
        ("M8S", "savage_m8s", "零式 M8S", "零式"),
        ("次重量級3", "savage_m7s", "零式 M7S", "零式"),
        ("M7S", "savage_m7s", "零式 M7S", "零式"),
        ("次重量級2", "savage_m6s", "零式 M6S", "零式"),
        ("M6S", "savage_m6s", "零式 M6S", "零式"),
        ("次重量級1", "savage_m5s", "零式 M5S", "零式"),
        ("M5S", "savage_m5s", "零式 M5S", "零式"),
        ("輕量級4", "savage_m4s", "零式 M4S", "零式"),
        ("M4S", "savage_m4s", "零式 M4S", "零式"),
        ("輕量級3", "savage_m3s", "零式 M3S", "零式"),
        ("M3S", "savage_m3s", "零式 M3S", "零式"),
        ("輕量級2", "savage_m2s", "零式 M2S", "零式"),
        ("M2S", "savage_m2s", "零式 M2S", "零式"),
        ("輕量級1", "savage_m1s", "零式 M1S", "零式"),
        ("M1S", "savage_m1s", "零式 M1S", "零式"),
        ("黑暗之雲", "chaotic_cloud_of_darkness", "滅 黑暗之雲", "滅"),
        ("暗之雲", "chaotic_cloud_of_darkness", "滅 黑暗之雲", "滅"),
        ("澤蓮", "extreme_zelenia", "極 澤蓮尼亞", "極 / 幻"),
        ("永恆女王", "extreme_queen_eternal", "極 永恆女王", "極 / 幻"),
        ("朱雀", "unreal_suzaku", "幻 朱雀", "極 / 幻"),
        ("白虎", "unreal_byakko", "幻 白虎", "極 / 幻"),
    ];

    private static readonly string[] SuffixesToStrip =
    [
        "殲滅戰", "討滅戰", "征魂戰", "破壞作戰", "驗證戰", "機神城",
        "激鬥戰", "混沌戰", "討伐戰", "作戰", "戰爭",
    ];

    /// <summary>
    /// 僅供網頁連結後備使用（若沒有對應副本，回傳空字串，不再誤判為 M5S）。
    /// </summary>
    public static string GuessKey(string dutyName)
    {
        if (string.IsNullOrWhiteSpace(dutyName)) return "";
        var dutyNorm = NormalizeText(dutyName);
        var dutyTier = DetectTier(dutyNorm, "");

        foreach (var (kw, key, _, cat) in Rules)
        {
            var kwNorm = NormalizeText(kw);
            if (!ContainsWithDigitBoundary(dutyNorm, kwNorm))
                continue;

            var ruleTier = DetectTierFromCategory(cat);
            if (!TiersCompatible(dutyTier, ruleTier, dutyNorm, kwNorm))
                continue;

            return key;
        }
        return "";
    }

    /// <summary>
    /// 針對實際已載入的 EncounterMeta 清單精準對應招募副本。
    /// 無對應時回傳 null（避免把普通本、尋寶或普通討伐誤配到高難度排行）。
    /// </summary>
    public static EncounterMeta? MatchEncounter(
        string dutyName,
        uint dutyId,
        IReadOnlyCollection<EncounterMeta> loadedEncounters)
    {
        if (loadedEncounters.Count == 0)
            return null;

        // 1. 若來源 JSON 明確提供 ContentFinderConditionId，直接精準比對
        if (dutyId != 0)
        {
            var byCfc = loadedEncounters.FirstOrDefault(e => e.ContentFinderConditionId == dutyId);
            if (byCfc != null)
                return byCfc;
        }

        if (string.IsNullOrWhiteSpace(dutyName))
            return null;

        var dutyNorm = NormalizeText(dutyName);
        var dutyTier = DetectTier(dutyNorm, "");
        var dutyCore = StripTierAndSuffixes(dutyNorm, dutyTier);

        // 2. 先比對內建已知關鍵字規則（且必須確實存在於已載入清單）
        var ruleKey = GuessKey(dutyName);
        if (!string.IsNullOrEmpty(ruleKey))
        {
            var byRule = loadedEncounters.FirstOrDefault(e =>
                string.Equals(e.Key, ruleKey, StringComparison.OrdinalIgnoreCase));
            if (byRule != null)
                return byRule;
        }

        // 3. 動態比對所有已載入副本的 RawName / Label（自動支援未來新增副本、幻巧與極神）
        EncounterMeta? bestMatch = null;
        var bestScore = 0;

        foreach (var enc in loadedEncounters)
        {
            var candidates = new List<(string Name, bool IsRaw)> { (enc.RawName, true), (enc.Label, false) };
            foreach (var (rawCand, isRaw) in candidates)
            {
                if (string.IsNullOrWhiteSpace(rawCand))
                    continue;

                var encNorm = NormalizeText(rawCand);
                var encTier = DetectTier(encNorm, enc.Category);

                // 若其中一方有明確難度層級（零式 / 絕 / 滅 / 幻 / 極），雙方必須相符
                if (!TiersCompatibleStrict(dutyTier, encTier))
                    continue;

                var encCore = StripTierAndSuffixes(encNorm, encTier);
                if (string.IsNullOrEmpty(dutyCore) || string.IsNullOrEmpty(encCore))
                    continue;

                var score = 0;
                if (string.Equals(dutyNorm, encNorm, StringComparison.Ordinal))
                {
                    score = 1000;
                }
                else if (string.Equals(dutyCore, encCore, StringComparison.Ordinal))
                {
                    score = 900;
                }
                else if (ContainsWithDigitBoundary(encNorm, dutyNorm) && dutyNorm.Length >= 4)
                {
                    score = 800 + dutyNorm.Length;
                }
                else if (ContainsWithDigitBoundary(dutyNorm, encNorm) && encNorm.Length >= 4)
                {
                    score = 780 + encNorm.Length;
                }
                else if (dutyCore.Length >= 2 && encCore.Length >= 2)
                {
                    // 例如 PF: "阿卡狄亞零式登天鬥技場 次重量級1" vs JSON: "阿卡狄亞零式登天鬥技場 次重量級1 M5S"
                    // 或 PF: "幻 青龍征魂戰" vs JSON: "幻 青龍"
                    // 或 PF: "絕 歐米茄驗證戰" vs JSON: "絕 歐米茄"
                    if (encCore.StartsWith(dutyCore, StringComparison.Ordinal))
                    {
                        score = 650 + dutyCore.Length;
                    }
                    else if (dutyCore.StartsWith(encCore, StringComparison.Ordinal))
                    {
                        score = 640 + encCore.Length;
                    }
                    else if (dutyCore.Length >= 3 && ContainsWithDigitBoundary(encCore, dutyCore))
                    {
                        score = 520 + dutyCore.Length;
                    }
                    else if (encCore.Length >= 3 && ContainsWithDigitBoundary(dutyCore, encCore))
                    {
                        score = 500 + encCore.Length;
                    }
                }

                if (score > 0 && isRaw)
                    score += 5;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestMatch = enc;
                }
            }
        }

        return bestScore >= 500 ? bestMatch : null;
    }

    public static string DisplayLabel(string key, string fallbackName)
    {
        foreach (var (_, k, label, _) in Rules)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return label;
        return string.IsNullOrWhiteSpace(fallbackName) ? key : fallbackName;
    }

    public static string NormalizeCategory(string key, string rawCategory)
    {
        if (!string.IsNullOrWhiteSpace(rawCategory))
        {
            if (rawCategory.Contains("極") || rawCategory.Contains("幻")) return "極 / 幻";
            if (rawCategory.Contains("絕")) return "絕境戰";
            if (rawCategory.Contains("滅")) return "滅";
            if (rawCategory.Contains("零")) return "零式";
        }
        foreach (var (_, k, _, cat) in Rules)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return cat;
        return "零式";
    }

    internal static string NormalizeText(string input)
    {
        var formKc = input.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant();
        var sb = new StringBuilder(formKc.Length);
        foreach (var ch in formKc)
        {
            if (char.IsWhiteSpace(ch)) continue;
            if (ch is '·' or '・' or '‧' or '•' or '-' or '–' or '—' or ':' or '：' or '(' or ')' or '（' or '）' or '[' or ']' or '【' or '】')
                continue;

            var mapped = ch switch
            {
                '闇' => '暗',
                '豔' => '艷',
                '臺' => '台',
                '裡' => '裏',
                '衆' => '眾',
                '爲' => '為',
                _ => ch,
            };
            sb.Append(mapped);
        }
        return sb.ToString();
    }

    private static string DetectTier(string normalized, string rawCategory)
    {
        if (normalized.Contains("零式", StringComparison.Ordinal) ||
            System.Text.RegularExpressions.Regex.IsMatch(normalized, @"(?<![a-z])m\d+s(?![a-z0-9])"))
            return "零式";

        if (normalized.StartsWith("絕", StringComparison.Ordinal) ||
            normalized.Contains("絕境戰", StringComparison.Ordinal) ||
            rawCategory.Contains("絕", StringComparison.Ordinal))
            return "絕";

        if (normalized.StartsWith("滅", StringComparison.Ordinal) ||
            rawCategory.Contains("滅", StringComparison.Ordinal))
            return "滅";

        if (normalized.StartsWith("幻", StringComparison.Ordinal))
            return "幻";

        if (normalized.StartsWith("極", StringComparison.Ordinal))
            return "極";

        if (rawCategory.Contains("零", StringComparison.Ordinal))
            return "零式";

        return "";
    }

    private static string DetectTierFromCategory(string category)
    {
        if (category.Contains("零", StringComparison.Ordinal)) return "零式";
        if (category.Contains("絕", StringComparison.Ordinal)) return "絕";
        if (category.Contains("滅", StringComparison.Ordinal)) return "滅";
        return "";
    }

    private static bool TiersCompatibleStrict(string dutyTier, string encTier)
    {
        // 若排行副本本身屬於特定高難度層級，招募副本必須具備相同層級（防止普通本誤配極/零式）
        if (!string.IsNullOrEmpty(encTier) || !string.IsNullOrEmpty(dutyTier))
            return string.Equals(dutyTier, encTier, StringComparison.Ordinal);
        return true;
    }

    private static bool TiersCompatible(string dutyTier, string ruleTier, string dutyNorm, string kwNorm)
    {
        // 針對極/幻關鍵字若規則分類是「極 / 幻」，改檢查關鍵字自身前綴或明確難度標記
        if (string.IsNullOrEmpty(ruleTier))
        {
            return dutyTier is "極" or "幻";
        }
        if (ruleTier == "滅" && (kwNorm.Contains("黑暗之雲") || kwNorm.Contains("暗之雲")))
        {
            return dutyTier == "滅" || string.IsNullOrEmpty(dutyTier);
        }
        return string.Equals(dutyTier, ruleTier, StringComparison.Ordinal);
    }

    private static string StripTierAndSuffixes(string normalized, string tier)
    {
        var s = normalized;
        if (!string.IsNullOrEmpty(tier) && s.StartsWith(tier, StringComparison.Ordinal))
            s = s[tier.Length..];

        // 移除尾端括號外殘留的 m5s / m6s / m8s 等英文代號以便核心比對（僅當開頭已有中文名稱）
        var withoutTrailingCode = System.Text.RegularExpressions.Regex.Replace(s, @"m\d+s$", "");
        if (withoutTrailingCode.Length >= 4)
            s = withoutTrailingCode;

        foreach (var suffix in SuffixesToStrip)
        {
            if (s.Length > suffix.Length && s.EndsWith(suffix, StringComparison.Ordinal))
                s = s[..^suffix.Length];
        }
        return s;
    }

    private static bool ContainsWithDigitBoundary(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(needle)) return false;
        var idx = haystack.IndexOf(needle, StringComparison.Ordinal);
        while (idx >= 0)
        {
            var endIdx = idx + needle.Length;
            var endsWithDigit = char.IsAsciiDigit(needle[^1]);
            var nextIsDigit = endIdx < haystack.Length && char.IsAsciiDigit(haystack[endIdx]);
            if (!(endsWithDigit && nextIsDigit))
                return true;
            idx = haystack.IndexOf(needle, idx + 1, StringComparison.Ordinal);
        }
        return false;
    }
}

public static class JobMap
{
    private static readonly Dictionary<uint, string> ById = new()
    {
        [19] = "騎士", [21] = "戰士", [32] = "暗騎", [37] = "絕槍",
        [24] = "白魔", [28] = "學者", [33] = "占星", [40] = "賢者",
        [20] = "武僧", [22] = "龍騎", [30] = "忍者", [34] = "武士",
        [39] = "鐮魂", [41] = "蝰蛇",
        [23] = "詩人", [31] = "機工", [38] = "舞者",
        [25] = "黑魔", [27] = "召喚", [35] = "赤魔", [42] = "繪靈",
    };

    private static readonly Dictionary<string, string> ByAlias = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Paladin"] = "騎士", ["PLD"] = "騎士",
        ["Warrior"] = "戰士", ["WAR"] = "戰士",
        ["DarkKnight"] = "暗騎", ["Dark Knight"] = "暗騎", ["DRK"] = "暗騎",
        ["Gunbreaker"] = "絕槍", ["GNB"] = "絕槍",
        ["WhiteMage"] = "白魔", ["White Mage"] = "白魔", ["WHM"] = "白魔",
        ["Scholar"] = "學者", ["SCH"] = "學者",
        ["Astrologian"] = "占星", ["AST"] = "占星",
        ["Sage"] = "賢者", ["SGE"] = "賢者",
        ["Monk"] = "武僧", ["MNK"] = "武僧",
        ["Dragoon"] = "龍騎", ["DRG"] = "龍騎",
        ["Ninja"] = "忍者", ["NIN"] = "忍者",
        ["Samurai"] = "武士", ["SAM"] = "武士",
        ["Reaper"] = "鐮魂", ["RPR"] = "鐮魂",
        ["Viper"] = "蝰蛇", ["VPR"] = "蝰蛇",
        ["Bard"] = "詩人", ["BRD"] = "詩人",
        ["Machinist"] = "機工", ["MCH"] = "機工",
        ["Dancer"] = "舞者", ["DNC"] = "舞者",
        ["BlackMage"] = "黑魔", ["Black Mage"] = "黑魔", ["BLM"] = "黑魔",
        ["Summoner"] = "召喚", ["SMN"] = "召喚",
        ["RedMage"] = "赤魔", ["Red Mage"] = "赤魔", ["RDM"] = "赤魔",
        ["Pictomancer"] = "繪靈", ["PCT"] = "繪靈",
    };

    public static string FromClassJobId(uint id) => ById.TryGetValue(id, out var s) ? s : "";

    public static string Normalize(string raw)
    {
        var key = raw.Trim();
        return ByAlias.TryGetValue(key, out var zh) ? zh : key;
    }
}
