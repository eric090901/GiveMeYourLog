using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace GiveMeYourLog;

public sealed class ConfigWindow : Window
{
    private readonly XivtcRankingClient _ranking;
    private readonly PartyFinderService _pfService;
    private readonly LocalCidCache _cidCache;
    private readonly CharaCardResolver _cardResolver;
    private string _testCidInput = "";

    public ConfigWindow(
        XivtcRankingClient ranking,
        PartyFinderService pfService,
        LocalCidCache cidCache,
        CharaCardResolver cardResolver)
        : base("GiveMeYourLog - 設定###GiveMeYourLogConfig")
    {
        _ranking = ranking;
        _pfService = pfService;
        _cidCache = cidCache;
        _cardResolver = cardResolver;
        Size = new Vector2(740, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var cfg = Plugin.Configuration;

        ImGui.TextWrapped("本版本支援手動解析成員：僅在使用者手動點擊「解析成員」時才向遊戲請求該團未知 CID 的冒險者銘牌，不會自動全表掃描，也不會上傳任何本機資料。");
        ImGui.Separator();

        var availW = ImGui.GetContentRegionAvail().X;
        var wideInputW = Math.Clamp(availW - 220f, 180f, 480f);

        var webTpl = cfg.WebsiteTemplate ?? "";
        ImGui.SetNextItemWidth(wideInputW);
        if (ImGui.InputText("網頁範本 ({0}=副本key)", ref webTpl, 256))
            cfg.WebsiteTemplate = webTpl;
        ImGui.SameLine();
        if (ImGui.Button("開網頁"))
        {
            var effective = string.IsNullOrWhiteSpace(cfg.WebsiteTemplate)
                ? Configuration.DefaultWebsiteTemplate
                : cfg.WebsiteTemplate;
            var testUrl = effective.Contains("{0}")
                ? string.Format(effective, "savage_m5s")
                : effective;
            if (testUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                testUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                Util.OpenLink(testUrl);
        }

        var profileTpl = cfg.ProfileUrlTemplate ?? "";
        ImGui.SetNextItemWidth(wideInputW);
        if (ImGui.InputText("成績單範本 ({name},{server})", ref profileTpl, 256))
            cfg.ProfileUrlTemplate = profileTpl;
        ImGui.SameLine();
        if (ImGui.Button("還原預設"))
            cfg.ProfileUrlTemplate = Configuration.DefaultProfileUrlTemplate;

        var baseUrl = cfg.DataBaseUrl ?? "";
        ImGui.SetNextItemWidth(wideInputW);
        if (ImGui.InputText("JSON 根網址 (可選)", ref baseUrl, 256))
            cfg.DataBaseUrl = baseUrl;
        ImGui.TextWrapped("若網站採用 encounters.json + rankings/{key}.json 且站方允許讀取，填入根網址即可自動抓取全部副本。");

        var cacheMin = cfg.CacheMinutes;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt("快取時間（分鐘）", ref cacheMin))
            cfg.CacheMinutes = Math.Clamp(cacheMin, 10, 1440);

        var showAdps = cfg.ShowAdps;
        if (ImGui.Checkbox("顯示 aDPS", ref showAdps)) cfg.ShowAdps = showAdps;
        ImGui.SameLine();
        var showUptime = cfg.ShowUptime;
        if (ImGui.Checkbox("顯示 GCD%", ref showUptime)) cfg.ShowUptime = showUptime;
        ImGui.SameLine();
        var showDeaths = cfg.ShowDeaths;
        if (ImGui.Checkbox("顯示死亡數", ref showDeaths)) cfg.ShowDeaths = showDeaths;
        ImGui.SameLine();
        var filterWorld = cfg.FilterByWorld;
        if (ImGui.Checkbox("依伺服器精準比對", ref filterWorld)) cfg.FilterByWorld = filterWorld;

        ImGui.Separator();
        ImGui.TextUnformatted("手動冒險者銘牌（CharaCard）解析設定");

        var enableManual = cfg.EnableManualCardResolve;
        if (ImGui.Checkbox("啟用「解析成員」按鈕（手動點擊才發請求）", ref enableManual))
            cfg.EnableManualCardResolve = enableManual;

        var autoClose = cfg.AutoCloseResolvedCard;
        if (ImGui.Checkbox("解析成功後自動關閉名片視窗（減少閃現）", ref autoClose))
            cfg.AutoCloseResolvedCard = autoClose;

        var passiveCapture = cfg.PassiveCaptureCharaCard;
        if (ImGui.Checkbox("手動查看他人名片時順便寫入本機快取（零額外請求）", ref passiveCapture))
            cfg.PassiveCaptureCharaCard = passiveCapture;

        var cooldownMs = cfg.CharaCardCooldownMs;
        ImGui.SetNextItemWidth(140);
        if (ImGui.InputInt("請求間隔冷卻（毫秒）", ref cooldownMs))
            cfg.CharaCardCooldownMs = Math.Clamp(cooldownMs, 800, 10000);

        ImGui.SetNextItemWidth(220);
        ImGui.InputText("測試解析單一 CID", ref _testCidInput, 32);
        ImGui.SameLine();
        if (ImGui.Button("測試解析"))
        {
            if (ulong.TryParse(_testCidInput.Trim(), out var testCid) && testCid >= PartyFinderService.MinValidContentId)
                _cardResolver.EnqueueListing("manual_test", [testCid]);
        }

        ImGui.TextUnformatted($"狀態：{_cardResolver.GlobalStatus}");
        if (_cardResolver.IsBusy)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("取消佇列"))
                _cardResolver.CancelAll();
        }

        ImGui.Separator();
        ImGui.TextUnformatted($"本機 CID 快取：目前儲存 {_cidCache.Count} 位玩家");
        ImGui.SameLine();
        if (ImGui.Button("清空本機快取"))
            _cidCache.Clear();
        ImGui.SameLine();
        if (ImGui.Button("PF / 名片結構診斷寫入 /xllog"))
        {
            _pfService.DumpDiagnosticsToLog();
            _cardResolver.DumpDiagnosticsToLog();
        }

        ImGui.Separator();
        ImGui.TextUnformatted("自訂副本 JSON 來源（支援公開 URL 或本機 .json 檔）：");

        var urlInputW = Math.Clamp(ImGui.GetContentRegionAvail().X - 180f, 180f, 520f);
        var removeIdx = -1;
        for (var i = 0; i < cfg.Sources.Count; i++)
        {
            var src = cfg.Sources[i];
            ImGui.PushID($"src_{i}");

            var key = src.Key ?? "";
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputText("Key", ref key, 64)) src.Key = key;
            ImGui.SameLine();

            var label = src.Label ?? "";
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputText("名稱", ref label, 32)) src.Label = label;
            ImGui.SameLine();

            var cat = src.Category ?? "";
            ImGui.SetNextItemWidth(70);
            if (ImGui.InputText("分類", ref cat, 16)) src.Category = cat;
            ImGui.SameLine();

            if (ImGui.Button("刪除")) removeIdx = i;

            var url = src.JsonUrlOrPath ?? "";
            ImGui.SetNextItemWidth(urlInputW);
            if (ImGui.InputText("JSON URL / 本機路徑", ref url, 512))
                src.JsonUrlOrPath = url;

            ImGui.Separator();
            ImGui.PopID();
        }

        if (removeIdx >= 0 && removeIdx < cfg.Sources.Count)
            cfg.Sources.RemoveAt(removeIdx);

        if (ImGui.Button("新增來源"))
            cfg.Sources.Add(new EncounterSource("new_enc", "新副本", "零式", ""));
        ImGui.SameLine();
        if (ImGui.Button("儲存並立即更新"))
        {
            cfg.Save();
            _ = _ranking.RefreshAsync(force: true);
        }
    }
}
