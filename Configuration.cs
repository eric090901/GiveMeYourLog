using Dalamud.Configuration;

namespace GiveMeYourLog;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const string DefaultWebsiteTemplate    = "https://ranking.xivtc.com/#enc={0}&patch=__VALID__";
    public const string DefaultProfileUrlTemplate = "https://ranking.xivtc.com/#view=me&name={name}&psrv={server}";
    public const string DefaultDataBaseUrl        = "https://ranking.xivtc.com/data";

    public int Version { get; set; } = 4;

    // 瀏覽器開啟副本排行榜的範本；{0} 會替換為副本 key（例如 savage_m5s）
    public string WebsiteTemplate { get; set; } = DefaultWebsiteTemplate;

    // 瀏覽器開啟個人成績單的範本；{name} 與 {server} 會自動進行 URL 編碼
    public string ProfileUrlTemplate { get; set; } = DefaultProfileUrlTemplate;

    // 已確認單本排名檔位於 /data/rankings/savage_m5s.json
    public string DataBaseUrl { get; set; } = DefaultDataBaseUrl;

    // 若 encounters.json 未成功載入，會自動退回使用此清單的 Key 搭配 DataBaseUrl 抓取；
    // 若某副本要單獨指定其他 URL 或本機 .json 檔，也可直接填在 JsonUrlOrPath。
    // 預設留空，避免 Newtonsoft.Json 反序列化時重複 append 預設項目；若需自訂來源可在 Plugin.cs 初始化或於設定視窗新增
    public List<EncounterSource> Sources { get; set; } = [];

    public int CacheMinutes { get; set; } = 360;
    public bool ShowAdps { get; set; } = true;
    public bool ShowUptime { get; set; } = true;
    public bool ShowDeaths { get; set; } = true;
    public bool FilterByWorld { get; set; } = true;

    // 招募板 (PF) 戰績顯示基準：預設顯示目前招募副本本身成績（房主與非房主皆適用）
    public PfRankDisplayMode PfRankMode { get; set; } = PfRankDisplayMode.DutyBest;

    // B 方法：手動點擊才透過冒險者銘牌（AgentCharaCard）解析單團未知 ContentId
    public bool EnableManualCardResolve { get; set; } = true;
    public bool AutoCloseResolvedCard { get; set; } = true;
    public bool PassiveCaptureCharaCard { get; set; } = true;
    public int CharaCardCooldownMs { get; set; } = 1500;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

[Serializable]
public sealed class EncounterSource
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Category { get; set; } = "零式";
    public string JsonUrlOrPath { get; set; } = "";

    public EncounterSource() { }

    public EncounterSource(string key, string label, string category, string jsonUrlOrPath)
    {
        Key = key;
        Label = label;
        Category = category;
        JsonUrlOrPath = jsonUrlOrPath;
    }
}
