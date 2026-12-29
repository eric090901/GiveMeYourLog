using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace GiveMeYourLog;

public sealed class MainWindow : Window
{
    private static readonly string[] CategoryTabs = ["全部", "零式", "絕境戰", "滅", "極 / 幻"];

    private readonly XivtcRankingClient _ranking;
    private readonly PartyFinderService _pfService;
    private readonly LocalCidCache _cidCache;
    private readonly CharaCardResolver _cardResolver;
    private readonly Action _openConfig;
    private readonly Action<string> _openPfProfiles;
    private readonly Action _openPartyProfiles;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly List<(string Name, string World)> _recentQueries = [];

    private string _categoryTab = "全部";
    private string _searchName = "";
    private string _searchWorld = "";
    private string _pfFilter = "";
    private string _pfCategoryFilter = PfCategoryMap.All;
    private bool _pfOnlyMultiMember;
    private bool _pfOnlyRanked;
    private bool _switchToManualTab;
    private bool _switchToAllCategoryTab;
    private string _focusEncounterKey = "";
    private string _focusEncounterLabel = "";

    public MainWindow(
        XivtcRankingClient ranking,
        PartyFinderService pfService,
        LocalCidCache cidCache,
        CharaCardResolver cardResolver,
        Action openConfig,
        Action<string> openPfProfiles,
        Action openPartyProfiles)
        : base("GiveMeYourLog - 招募與隊伍排名###GiveMeYourLogMain")
    {
        _ranking = ranking;
        _pfService = pfService;
        _cidCache = cidCache;
        _cardResolver = cardResolver;
        _openConfig = openConfig;
        _openPfProfiles = openPfProfiles;
        _openPartyProfiles = openPartyProfiles;
        Size = new Vector2(1100, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenManualSearch(string playerName, string worldName, string focusEncounterKey = "", string focusEncounterLabel = "")
    {
        var name = playerName.Trim();
        var world = worldName.Trim();
        if (string.IsNullOrEmpty(name)) return;

        _searchName = name;
        _searchWorld = world;
        _focusEncounterKey = focusEncounterKey.Trim();
        _focusEncounterLabel = focusEncounterLabel.Trim();
        RecordRecentQuery(name, world);
        _switchToManualTab = true;
        if (!string.IsNullOrEmpty(_focusEncounterKey))
            _switchToAllCategoryTab = true;
        IsOpen = true;
    }

    private void RecordRecentQuery(string name, string world)
    {
        var cleanName = name.Trim();
        var cleanWorld = world.Trim();
        if (string.IsNullOrEmpty(cleanName)) return;

        _recentQueries.RemoveAll(q =>
            string.Equals(q.Name, cleanName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(q.World, cleanWorld, StringComparison.OrdinalIgnoreCase));
        _recentQueries.Insert(0, (cleanName, cleanWorld));
        if (_recentQueries.Count > 10)
            _recentQueries.RemoveRange(10, _recentQueries.Count - 10);
    }

    public override void Draw()
    {
        var cfg = Plugin.Configuration;

        if (ImGui.Button(_ranking.IsLoading ? "更新中..." : "更新排行資料"))
            _ = _ranking.RefreshAsync(force: true);

        ImGui.SameLine();
        if (ImGui.Button("設定"))
            _openConfig();

        ImGui.SameLine();
        if (ImGui.Button("開啟工具箱成績單網頁"))
            OpenEncounterUrl(cfg.WebsiteTemplate, "savage_m5s");

        ImGui.SameLine();
        ImGui.TextUnformatted($"本機 CID 快取：{_cidCache.Count} 人 | 已捕獲 PF：{_pfService.CapturedCount} 筆");

        ImGui.TextWrapped(_ranking.Status);
        ImGui.Separator();

        if (ImGui.BeginTabBar("MainViewTabs"))
        {
            if (ImGui.BeginTabItem("招募板 (PF)"))
            {
                DrawPartyFinderTab(cfg);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("隊伍成員"))
            {
                if (ImGui.Button("隊員個人成績單總覽"))
                    _openPartyProfiles();
                ImGui.SameLine();
                ImGui.TextUnformatted("（也可直接點擊下方每位成員右側的「成績單」或「查」）");
                DrawCategoryFilter();
                DrawMemberTable(CollectPartyRows(), cfg, showActions: true, highlightEncounterKey: "");
                ImGui.EndTabItem();
            }

            // 僅在點擊「查房主」的那一幀帶入 SetSelected 切換分頁，平時不顯示關閉按鈕
            bool manualOpen;
            if (_switchToManualTab)
            {
                var dummyOpen = true;
                _switchToManualTab = false;
                manualOpen = ImGui.BeginTabItem("手動查詢", ref dummyOpen, ImGuiTabItemFlags.SetSelected);
            }
            else
            {
                manualOpen = ImGui.BeginTabItem("手動查詢");
            }

            if (manualOpen)
            {
                DrawManualSearchTab(cfg);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }
    }

    private void DrawPartyFinderTab(Configuration cfg)
    {
        var allSnaps = _pfService.GetSnapshots();
        var categoryCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var opt in PfCategoryMap.FilterOptions)
            categoryCounts[opt] = 0;

        categoryCounts[PfCategoryMap.All] = allSnaps.Count;
        foreach (var s in allSnaps)
        {
            var cat = string.IsNullOrEmpty(s.PfCategory) ? PfCategoryMap.None : s.PfCategory;
            categoryCounts[cat] = categoryCounts.GetValueOrDefault(cat, 0) + 1;
        }

        // 1. 遊戲 PF 同款分類下拉選單 + 篩選開關
        var currentCount = categoryCounts.GetValueOrDefault(_pfCategoryFilter, 0);
        ImGui.SetNextItemWidth(190);
        if (ImGui.BeginCombo("招募分類", $"{_pfCategoryFilter} ({currentCount})"))
        {
            foreach (var opt in PfCategoryMap.FilterOptions)
            {
                var isSelected = _pfCategoryFilter == opt;
                var cnt = categoryCounts.GetValueOrDefault(opt, 0);
                var label = $"{opt} ({cnt})";
                if (ImGui.Selectable(label, isSelected))
                    _pfCategoryFilter = opt;
                if (isSelected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        var rankMode = cfg.PfRankMode;
        ImGui.SetNextItemWidth(175);
        if (ImGui.BeginCombo("戰績基準", GetRankModeShortLabel(rankMode)))
        {
            foreach (var mode in new[]
            {
                PfRankDisplayMode.DutyBest,
                PfRankDisplayMode.DutyPreferSameJob,
                PfRankDisplayMode.DutyFallbackAll,
                PfRankDisplayMode.OverallBest,
            })
            {
                var selected = rankMode == mode;
                if (ImGui.Selectable(GetRankModeMenuLabel(mode), selected))
                {
                    cfg.PfRankMode = mode;
                    cfg.Save();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(GetRankModeTooltip(mode));
                    ImGui.EndTooltip();
                }
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(GetRankModeTooltip(rankMode));
            ImGui.EndTooltip();
        }

        ImGui.SameLine();
        ImGui.Checkbox("僅多人", ref _pfOnlyMultiMember);
        ImGui.SameLine();
        ImGui.Checkbox("僅有戰績", ref _pfOnlyRanked);
        ImGui.SameLine();
        if (ImGui.Button("重置篩選"))
        {
            _pfCategoryFilter = PfCategoryMap.All;
            _pfFilter = "";
            _pfOnlyMultiMember = false;
            _pfOnlyRanked = false;
        }

        // 2. 快捷分類切換按鈕列（自動換行不超出視窗寬度）
        DrawQuickCategoryBar(categoryCounts);

        // 3. 關鍵字 + 操作與診斷列
        ImGui.SetNextItemWidth(220);
        ImGui.InputText("篩選副本 / 房主 / 說明", ref _pfFilter, 64);
        ImGui.SameLine();
        if (ImGui.Button("清除 PF 快照"))
            _pfService.ClearSnapshots();
        ImGui.SameLine();
        if (ImGui.Button("讀取檢視中招募"))
            _pfService.ReadLastViewedListing(forceLog: true);
        ImGui.SameLine();
        if (ImGui.Button("診斷 PF 結構"))
        {
            _pfService.DumpDiagnosticsToLog();
            _cardResolver.DumpDiagnosticsToLog();
        }

        // 4. 招募詳情與 B 方法解析狀態列
        ImGui.TextUnformatted($"詳情讀取狀態：{_pfService.LastDetailStatus}");
        ImGui.TextUnformatted($"名片解析狀態：{_cardResolver.GlobalStatus}");
        if (_cardResolver.IsBusy)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("取消佇列"))
                _cardResolver.CancelAll();
        }

        ImGui.Separator();

        var filtered = allSnaps.Where(s =>
        {
            if (_pfCategoryFilter != PfCategoryMap.All && s.PfCategory != _pfCategoryFilter)
                return false;
            if (_pfOnlyMultiMember && s.OccupiedSlots < 2 && s.OtherContentIds.Count == 0)
                return false;
            if (_pfOnlyRanked)
            {
                var enc = _ranking.ResolveEncounterForPf(s);
                var leaderRes = _ranking.QueryForPfMember(s.LeaderName, s.LeaderWorld, enc, ResolveLeaderSlotJob(s), cfg.PfRankMode);
                var hasMemberRank = false;
                if (leaderRes.DisplayedEntry == null)
                {
                    foreach (var cid in s.OtherContentIds)
                    {
                        if (!_cidCache.TryGet(cid, out var mp)) continue;
                        var mJob = s.MemberClassJobs.TryGetValue(cid, out var mjId) ? JobMap.FromClassJobId(mjId) : "";
                        var mRes = _ranking.QueryForPfMember(mp.Name, mp.World, enc, mJob, cfg.PfRankMode);
                        if (mRes.DisplayedEntry != null)
                        {
                            hasMemberRank = true;
                            break;
                        }
                    }
                }
                if (leaderRes.DisplayedEntry == null && !hasMemberRank)
                    return false;
            }
            if (!string.IsNullOrWhiteSpace(_pfFilter))
            {
                var match = s.DutyName.Contains(_pfFilter, StringComparison.OrdinalIgnoreCase)
                         || s.LeaderName.Contains(_pfFilter, StringComparison.OrdinalIgnoreCase)
                         || s.Description.Contains(_pfFilter, StringComparison.OrdinalIgnoreCase)
                         || s.PfCategory.Contains(_pfFilter, StringComparison.OrdinalIgnoreCase);
                if (!match) return false;
            }
            return true;
        }).ToList();

        if (filtered.Count == 0)
        {
            ImGui.TextUnformatted(allSnaps.Count == 0
                ? "目前尚未捕獲招募資料。請在遊戲中打開或刷新招募板（Party Finder）。"
                : "目前篩選條件下沒有符合的招募，請切換「招募分類」或點擊「重置篩選」。");
            return;
        }

        ImGui.TextUnformatted($"顯示 {filtered.Count} / {allSnaps.Count} 筆招募");

        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("PfTable", 5, flags)) return;

        ImGui.TableSetupColumn("分類 / 副本", ImGuiTableColumnFlags.WidthStretch, 0.85f);
        ImGui.TableSetupColumn("房主 / 該副本戰績", ImGuiTableColumnFlags.WidthStretch, 1.25f);
        ImGui.TableSetupColumn("隊員解析（可逐人分開查成績單）", ImGuiTableColumnFlags.WidthStretch, 2.75f);
        ImGui.TableSetupColumn("進度 / 招募說明", ImGuiTableColumnFlags.WidthStretch, 1.25f);
        ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthStretch, 1.05f);
        ImGui.TableHeadersRow();

        for (var i = 0; i < filtered.Count; i++)
        {
            var s = filtered[i];
            ImGui.PushID($"pf_{i}");
            ImGui.TableNextRow();

            var matchedEnc = _ranking.ResolveEncounterForPf(s);
            var matchedKey = matchedEnc?.Key ?? "";
            var matchedLabel = matchedEnc?.Label ?? "";
            var leaderSlotJob = ResolveLeaderSlotJob(s);

            // 欄位 1：分類 + 副本（若為目前點開詳情的招募則標記 [檢視中]，並標示排行對應副本）
            ImGui.TableNextColumn();
            TextColoredSafe(new Vector4(0.75f, 0.85f, 1.0f, 1f), $"[{s.PfCategory}]");
            if (_pfService.LastViewedListingId != 0 && s.Key == $"id:{_pfService.LastViewedListingId}")
            {
                ImGui.SameLine();
                TextColoredSafe(new Vector4(0.45f, 1.0f, 0.55f, 1f), "[檢視中]");
            }
            ImGui.TextUnformatted(string.IsNullOrEmpty(s.DutyName) ? "(未標註副本)" : s.DutyName);

            if (matchedEnc != null)
            {
                TextColoredSafe(new Vector4(0.50f, 0.88f, 1.0f, 1f), $"對應：{matchedEnc.Label}");
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"Key：{matchedEnc.Key}");
                    if (!string.IsNullOrEmpty(matchedEnc.RawName))
                        ImGui.TextUnformatted($"排行名稱：{matchedEnc.RawName}");
                    ImGui.EndTooltip();
                }
            }
            else if (!string.IsNullOrWhiteSpace(s.DutyName) && (s.IsHighEndDuty || s.PfCategory == PfCategoryMap.HighEndDuty))
            {
                TextColoredSafe(new Vector4(1.0f, 0.78f, 0.40f, 1f), "未匹配排行資料");
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"DutyId={s.DutyId}，目前未在已載入的 {_ranking.LoadedEncounters.Count} 個副本中找到對應項，暫改顯示全本最佳。");
                    ImGui.EndTooltip();
                }
            }
            else if (!string.IsNullOrWhiteSpace(s.DutyName))
            {
                TextColoredSafe(new Vector4(0.55f, 0.55f, 0.55f, 1f), "無對應排行副本");
            }

            // 欄位 2：房主 / 該招募副本戰績
            ImGui.TableNextColumn();
            var leaderWorld = string.IsNullOrEmpty(s.LeaderWorld) ? "" : $" ({s.LeaderWorld})";
            ImGui.TextUnformatted($"{s.LeaderName}{leaderWorld}");
            var leaderRes = _ranking.QueryForPfMember(s.LeaderName, s.LeaderWorld, matchedEnc, leaderSlotJob, cfg.PfRankMode);
            DrawPfMemberRankText(leaderRes, leaderSlotJob, includeEncounterPrefix: true, inlineArrow: false);

            // 欄位 3：隊員解析狀態（每位已辨識成員各自顯示該招募副本成績 + 附「成績單」與「查」按鈕）
            ImGui.TableNextColumn();
            var resolvedMembers = new List<(ulong Cid, CachedPlayer Player, string SlotJobName, PfMemberRankResult RankRes)>();
            var unresolvedCids = new List<ulong>();
            foreach (var cid in s.OtherContentIds)
            {
                var slotJobName = s.MemberClassJobs.TryGetValue(cid, out var jId) ? JobMap.FromClassJobId(jId) : "";
                if (_cidCache.TryGet(cid, out var p))
                {
                    var pRes = _ranking.QueryForPfMember(p.Name, p.World, matchedEnc, slotJobName, cfg.PfRankMode);
                    resolvedMembers.Add((cid, p, slotJobName, pRes));
                }
                else
                {
                    unresolvedCids.Add(cid);
                }
            }

            for (var mIdx = 0; mIdx < resolvedMembers.Count; mIdx++)
            {
                var m = resolvedMembers[mIdx];
                ImGui.PushID($"m_{mIdx}");

                if (ImGui.SmallButton("成績單"))
                    OpenProfileUrl(cfg, m.Player.Name, m.Player.World);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    var mwText = string.IsNullOrEmpty(m.Player.World) ? "" : $"（{m.Player.World}）";
                    ImGui.TextUnformatted($"開啟 {m.Player.Name}{mwText} 的個人成績單");
                    ImGui.EndTooltip();
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("查"))
                    OpenManualSearch(m.Player.Name, m.Player.World, matchedKey, matchedLabel);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(matchedEnc != null
                        ? $"於「手動查詢」置頂檢視 {m.Player.Name} 在「{matchedEnc.Label}」的戰績"
                        : $"於「手動查詢」分頁單獨檢視 {m.Player.Name} 的跨副本戰績");
                    ImGui.EndTooltip();
                }

                ImGui.SameLine();
                var slotJobTag = string.IsNullOrEmpty(m.SlotJobName) ? "" : $"[{m.SlotJobName}]";
                var worldTag = string.IsNullOrEmpty(m.Player.World) ? "" : $"({m.Player.World})";
                ImGui.TextUnformatted($"{slotJobTag}{m.Player.Name}{worldTag}");

                ImGui.SameLine();
                DrawPfMemberRankText(
                    m.RankRes,
                    m.SlotJobName,
                    includeEncounterPrefix: m.RankRes.IsFallbackOtherDuty || m.RankRes.IsUnmatchedDutyFallback || cfg.PfRankMode == PfRankDisplayMode.OverallBest,
                    inlineArrow: true);

                ImGui.PopID();
            }

            var expectedOthers = Math.Max(0, s.OccupiedSlots - 1);
            if (unresolvedCids.Count > 0)
            {
                var jobPreview = unresolvedCids
                    .Select(c => s.MemberClassJobs.TryGetValue(c, out var jId) ? JobMap.FromClassJobId(jId) : "")
                    .Where(n => !string.IsNullOrEmpty(n))
                    .ToList();
                var jobInfo = jobPreview.Count > 0 ? $"：{string.Join("/", jobPreview)}" : "";
                TextColoredSafe(new Vector4(1.0f, 0.85f, 0.45f, 1f),
                    $"已抓到 CID x{unresolvedCids.Count}{jobInfo}（點右側「解析成員」）");
            }
            else if (!s.HasDetailData && expectedOthers > 0)
            {
                TextColoredSafe(new Vector4(0.75f, 0.75f, 0.75f, 1f),
                    $"未知成員 x{expectedOthers}（請在遊戲 PF 點開該團查看詳情）");
            }
            else if (expectedOthers > resolvedMembers.Count)
            {
                var missing = expectedOthers - resolvedMembers.Count;
                TextColoredSafe(new Vector4(0.65f, 0.65f, 0.65f, 1f),
                    $"已檢視詳情但未見 CID x{missing}");
            }
            else if (resolvedMembers.Count == 0)
            {
                TextColoredSafe(new Vector4(0.65f, 0.65f, 0.65f, 1f), "僅房主 1 人");
            }

            var statusText = _cardResolver.GetListingStatus(s.Key);
            if (!string.IsNullOrEmpty(statusText))
                TextColoredSafe(new Vector4(0.55f, 0.9f, 0.9f, 1f), statusText);

            // 欄位 4：進度 / 招募說明
            ImGui.TableNextColumn();
            if (s.JobHints.Count > 0)
                ImGui.TextUnformatted($"職業：{string.Join("/", s.JobHints)}");
            if (!string.IsNullOrEmpty(s.Description))
                ImGui.TextWrapped(s.Description);

            // 欄位 5：操作
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("成績單"))
                OpenProfileUrl(cfg, s.LeaderName, s.LeaderWorld);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                var tipWorld = string.IsNullOrEmpty(s.LeaderWorld) ? "" : $"（{s.LeaderWorld}）";
                ImGui.TextUnformatted($"開啟房主 {s.LeaderName}{tipWorld} 的個人成績單");
                ImGui.EndTooltip();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("查房主"))
                OpenManualSearch(s.LeaderName, s.LeaderWorld, matchedKey, matchedLabel);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted("切換至「手動查詢」檢視房主跨副本戰績");
                ImGui.EndTooltip();
            }

            if (resolvedMembers.Count > 0 || unresolvedCids.Count > 0)
            {
                if (ImGui.SmallButton("成員明細"))
                    _openPfProfiles(s.Key);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted("開啟獨立視窗，將房主與每位隊員分開顯示與查詢個人成績單");
                    ImGui.EndTooltip();
                }
            }

            // B 方法：單團手動觸發「解析成員」
            if (unresolvedCids.Count > 0)
            {
                if (ImGui.SmallButton("解析成員"))
                    _cardResolver.EnqueueListing(s.Key, unresolvedCids);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"手動查詢這團 {unresolvedCids.Count} 個未知 CID 的冒險者銘牌，結果永久存於本機快取。");
                    ImGui.EndTooltip();
                }
            }
            else if (expectedOthers > resolvedMembers.Count)
            {
                ImGui.BeginDisabled();
                ImGui.SmallButton(s.HasDetailData ? "未見CID" : "先點詳情");
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(s.HasDetailData
                        ? "已讀取 LastViewedListing，但這些槽位的 ContentId 為 0 或未提供；可點「診斷 PF 結構」查看 pfdiag_dump.txt 的 Live Values。"
                        : "招募列表本身不含非房主 ContentId，請在遊戲招募板點開該團詳情後即會自動讀取。");
                    ImGui.EndTooltip();
                }
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void DrawQuickCategoryBar(Dictionary<string, int> categoryCounts)
    {
        var rowRightX = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var spacingX = ImGui.GetStyle().ItemSpacing.X;
        var framePadX = ImGui.GetStyle().FramePadding.X;

        for (var i = 0; i < PfCategoryMap.QuickOptions.Length; i++)
        {
            var opt = PfCategoryMap.QuickOptions[i];
            var cnt = categoryCounts.GetValueOrDefault(opt, 0);
            var text = $"{opt}({cnt})";
            var estWidth = ImGui.CalcTextSize(text).X + framePadX * 2f;

            if (i > 0)
            {
                var lastRight = ImGui.GetItemRectMax().X;
                if (lastRight + spacingX + estWidth < rowRightX)
                    ImGui.SameLine();
            }

            var active = _pfCategoryFilter == opt;
            if (active)
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.48f, 0.80f, 1.0f));

            if (ImGui.SmallButton(text))
                _pfCategoryFilter = opt;

            if (active)
                ImGui.PopStyleColor();
        }
    }

    private void DrawManualSearchTab(Configuration cfg)
    {
        ImGui.SetNextItemWidth(180);
        ImGui.InputText("角色名稱", ref _searchName, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(120);
        ImGui.InputText("伺服器(可選)", ref _searchWorld, 32);
        ImGui.SameLine();
        if (ImGui.Button("開成績單"))
        {
            RecordRecentQuery(_searchName, _searchWorld);
            OpenProfileUrl(cfg, _searchName, _searchWorld);
        }
        ImGui.SameLine();
        if (ImGui.Button("清除"))
        {
            _searchName = "";
            _searchWorld = "";
            _focusEncounterKey = "";
            _focusEncounterLabel = "";
        }

        if (_recentQueries.Count > 0)
        {
            ImGui.TextUnformatted("最近查詢：");
            ImGui.SameLine();
            for (var i = 0; i < _recentQueries.Count; i++)
            {
                var q = _recentQueries[i];
                if (i > 0) ImGui.SameLine();
                var chipLabel = string.IsNullOrEmpty(q.World) ? q.Name : $"{q.Name}({q.World})";
                var active = string.Equals(_searchName, q.Name, StringComparison.OrdinalIgnoreCase)
                          && string.Equals(_searchWorld, q.World, StringComparison.OrdinalIgnoreCase);
                if (active)
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.48f, 0.80f, 1.0f));
                if (ImGui.SmallButton($"{chipLabel}##rq_{i}"))
                {
                    _searchName = q.Name;
                    _searchWorld = q.World;
                }
                if (active)
                    ImGui.PopStyleColor();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("清空紀錄"))
                _recentQueries.Clear();
        }

        DrawCategoryFilter();

        var rows = new List<MemberRow>();
        if (!string.IsNullOrWhiteSpace(_searchName))
        {
            var entries = _ranking.Query(_searchName, _searchWorld, _categoryTab);
            if (!string.IsNullOrEmpty(_focusEncounterKey))
            {
                var focusLabel = string.IsNullOrEmpty(_focusEncounterLabel)
                    ? EncounterMap.DisplayLabel(_focusEncounterKey, _focusEncounterKey)
                    : _focusEncounterLabel;

                var focusEntries = entries
                    .Where(e => string.Equals(e.EncounterKey, _focusEncounterKey, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var otherEntries = entries
                    .Where(e => !string.Equals(e.EncounterKey, _focusEncounterKey, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                TextColoredSafe(new Vector4(0.50f, 0.88f, 1.0f, 1f), $"置頂招募副本：{focusLabel}");
                ImGui.SameLine();
                if (ImGui.SmallButton("取消置頂"))
                {
                    _focusEncounterKey = "";
                    _focusEncounterLabel = "";
                }

                if (focusEntries.Count == 0 && _categoryTab == "全部")
                {
                    TextColoredSafe(new Vector4(0.85f, 0.72f, 0.45f, 1f),
                        $"該玩家在「{focusLabel}」尚無公開紀錄（下方列出其他副本成績）。");
                }
                else if (focusEntries.Count > 0)
                {
                    entries = [.. focusEntries, .. otherEntries];
                }
            }

            rows.Add(new MemberRow
            {
                Name = _searchName.Trim(),
                World = _searchWorld.Trim(),
                CurrentJob = "手動",
                IsManual = true,
                Entries = entries,
            });
        }
        DrawMemberTable(rows, cfg, showActions: false, highlightEncounterKey: _focusEncounterKey);
    }

    private void DrawCategoryFilter()
    {
        if (ImGui.BeginTabBar("CategoryFilterTabs"))
        {
            foreach (var tab in CategoryTabs)
            {
                bool open;
                if (_switchToAllCategoryTab && tab == "全部")
                {
                    var dummyOpen = true;
                    _switchToAllCategoryTab = false;
                    open = ImGui.BeginTabItem(tab, ref dummyOpen, ImGuiTabItemFlags.SetSelected);
                }
                else
                {
                    open = ImGui.BeginTabItem(tab);
                }

                if (open)
                {
                    _categoryTab = tab;
                    ImGui.EndTabItem();
                }
            }
            ImGui.EndTabBar();
        }
    }

    private List<MemberRow> CollectPartyRows()
    {
        var rows = new List<MemberRow>();
        var local = Plugin.ObjectTable.LocalPlayer;
        var localName = local?.Name.TextValue ?? "";
        var localWorld = local != null && local.HomeWorld.IsValid ? local.HomeWorld.Value.Name.ToString() : "";

        if (Plugin.PartyList.Length > 0)
        {
            foreach (var member in Plugin.PartyList)
            {
                var name = member.Name.TextValue;
                var world = member.World.IsValid ? member.World.Value.Name.ToString() : "";
                var job = JobMap.FromClassJobId(member.ClassJob.RowId);
                var cid = unchecked((ulong)member.ContentId);

                if (cid != 0) _cidCache.Record(cid, name, world);

                var isSelf = !string.IsNullOrEmpty(localName)
                          && name == localName
                          && (string.IsNullOrEmpty(world) || world == localWorld);

                rows.Add(new MemberRow
                {
                    Name = name,
                    World = world,
                    CurrentJob = job,
                    IsSelf = isSelf,
                    Entries = _ranking.Query(name, world, _categoryTab),
                });
            }
            _cidCache.Flush();
        }
        else if (local != null)
        {
            rows.Add(new MemberRow
            {
                Name = localName,
                World = localWorld,
                CurrentJob = JobMap.FromClassJobId(local.ClassJob.RowId),
                IsSelf = true,
                Entries = _ranking.Query(localName, localWorld, _categoryTab),
            });
        }

        return rows;
    }

    private void DrawMemberTable(List<MemberRow> rows, Configuration cfg, bool showActions, string highlightEncounterKey)
    {
        var colCount = 7
            + (cfg.ShowAdps ? 1 : 0)
            + (cfg.ShowUptime ? 1 : 0)
            + (cfg.ShowDeaths ? 1 : 0)
            + (showActions ? 1 : 0);

        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("MemberRankTable", colCount, flags)) return;

        ImGui.TableSetupColumn("玩家");
        ImGui.TableSetupColumn("現職");
        ImGui.TableSetupColumn("副本");
        ImGui.TableSetupColumn("職業");
        ImGui.TableSetupColumn("名次");
        ImGui.TableSetupColumn("PR");
        ImGui.TableSetupColumn("rDPS");
        if (cfg.ShowAdps) ImGui.TableSetupColumn("aDPS");
        if (cfg.ShowUptime) ImGui.TableSetupColumn("GCD%");
        if (cfg.ShowDeaths) ImGui.TableSetupColumn("死亡");
        if (showActions) ImGui.TableSetupColumn("操作");
        ImGui.TableHeadersRow();

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var rowKey = $"{row.Name}@{row.World}#{row.IsManual}";
            var best = row.Entries.FirstOrDefault();

            ImGui.PushID($"row_{i}");
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            if (row.Entries.Count > 1)
            {
                var exp = _expanded.Contains(rowKey);
                if (ImGui.SmallButton(exp ? "▼" : "▶"))
                {
                    if (exp) _expanded.Remove(rowKey);
                    else _expanded.Add(rowKey);
                }
                ImGui.SameLine();
            }
            var prefix = row.IsSelf ? "★ " : "";
            var worldStr = string.IsNullOrEmpty(row.World) ? "" : $" ({row.World})";
            ImGui.TextUnformatted($"{prefix}{row.Name}{worldStr}");

            DrawEntryCells(row.CurrentJob, best, cfg, highlightEncounterKey);

            if (showActions)
            {
                ImGui.TableNextColumn();
                if (ImGui.SmallButton("成績單"))
                    OpenProfileUrl(cfg, row.Name, row.World);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"開啟 {row.Name}{worldStr} 的個人成績單");
                    ImGui.EndTooltip();
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("查"))
                    OpenManualSearch(row.Name, row.World);
            }

            if (_expanded.Contains(rowKey) && row.Entries.Count > 1)
            {
                foreach (var entry in row.Entries.Skip(1))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted("  └");
                    DrawEntryCells("", entry, cfg, highlightEncounterKey);
                    if (showActions)
                        ImGui.TableNextColumn();
                }
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private static void DrawEntryCells(string currentJob, RankingEntry? e, Configuration cfg, string highlightEncounterKey)
    {
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(currentJob);

        if (e == null)
        {
            ImGui.TableNextColumn();
            TextColoredSafe(new Vector4(0.65f, 0.65f, 0.65f, 1f), "未上榜");
            var emptyCols = 4 + (cfg.ShowAdps ? 1 : 0) + (cfg.ShowUptime ? 1 : 0) + (cfg.ShowDeaths ? 1 : 0);
            for (var c = 0; c < emptyCols; c++)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("—");
            }
            return;
        }

        ImGui.TableNextColumn();
        var isFocused = !string.IsNullOrEmpty(highlightEncounterKey)
                     && string.Equals(e.EncounterKey, highlightEncounterKey, StringComparison.OrdinalIgnoreCase);
        if (isFocused)
            TextColoredSafe(new Vector4(0.45f, 0.95f, 1.0f, 1f), $"★ {e.EncounterLabel}");
        else
            ImGui.TextUnformatted(e.EncounterLabel);
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(e.Job);
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(e.Rank > 0 ? $"#{e.Rank}/{e.SampleSize}" : "—");
        ImGui.TableNextColumn();
        TextColoredSafe(GetPrColor(e.Pr), e.Pr.HasValue ? $"{e.Pr}" : "—");

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(e.Rdps > 0 ? $"{e.Rdps:F0}" : "—");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            if (e.RdpsPct.HasValue)
                ImGui.TextUnformatted($"rDPS%：{e.RdpsPct.Value:F2}%");
            if (e.Dps.HasValue)
                ImGui.TextUnformatted($"DPS：{e.Dps.Value:F1}");
            if (e.ActivePercent.HasValue)
                ImGui.TextUnformatted($"活躍時間：{e.ActivePercent.Value:F2}%");
            if (e.GcdLengthMs.HasValue)
                ImGui.TextUnformatted($"平均 GCD：{e.GcdLengthMs.Value} ms");
            if (e.ClearTimeSeconds.HasValue)
            {
                var ts = TimeSpan.FromSeconds(e.ClearTimeSeconds.Value);
                ImGui.TextUnformatted($"通關時間：{(int)ts.TotalMinutes}:{ts.Seconds:D2}");
            }
            if (e.CritPct.HasValue || e.DhPct.HasValue)
                ImGui.TextUnformatted($"爆擊：{e.CritPct?.ToString("F1") ?? "—"}% | 直擊：{e.DhPct?.ToString("F1") ?? "—"}%");
            if (e.PosPct.HasValue || e.Potions.HasValue)
                ImGui.TextUnformatted($"身位：{e.PosPct?.ToString("F1") ?? "—"}% | 爆發藥：{e.Potions?.ToString() ?? "—"}");
            if (!string.IsNullOrEmpty(e.NameWas) || !string.IsNullOrEmpty(e.ServerWas))
                ImGui.TextUnformatted($"曾用：{e.NameWas ?? e.PlayerName} @ {e.ServerWas ?? e.Server}");
            if (!string.IsNullOrEmpty(e.ReportCode))
                ImGui.TextUnformatted($"報告：{e.ReportCode}{(e.FightId.HasValue ? $" #{e.FightId}" : "")}");
            ImGui.EndTooltip();
        }

        if (cfg.ShowAdps)
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(e.Adps.HasValue ? $"{e.Adps.Value:F0}" : "—");
        }
        if (cfg.ShowUptime)
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(e.GcdUptime.HasValue ? $"{e.GcdUptime.Value:F1}%" : "—");
        }
        if (cfg.ShowDeaths)
        {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(e.Deaths.HasValue ? $"{e.Deaths.Value}" : "—");
        }
    }

    internal static void TextColoredSafe(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    internal static Vector4 GetPrColor(int? pr) => pr switch
    {
        null => new Vector4(0.65f, 0.65f, 0.65f, 1f),
        100 => new Vector4(0.90f, 0.80f, 0.50f, 1f),
        >= 99 => new Vector4(0.89f, 0.41f, 0.63f, 1f),
        >= 95 => new Vector4(1.00f, 0.50f, 0.00f, 1f),
        >= 75 => new Vector4(0.64f, 0.21f, 0.93f, 1f),
        >= 50 => new Vector4(0.00f, 0.44f, 1.00f, 1f),
        >= 25 => new Vector4(0.12f, 0.90f, 0.00f, 1f),
        _ => new Vector4(0.55f, 0.55f, 0.55f, 1f),
    };

    private static void OpenEncounterUrl(string? template, string encKey)
    {
        try
        {
            var effectiveTemplate = string.IsNullOrWhiteSpace(template)
                ? Configuration.DefaultWebsiteTemplate
                : template;
            var safeKey = string.IsNullOrWhiteSpace(encKey) ? "savage_m5s" : encKey;
            var url = effectiveTemplate.Contains("{0}")
                ? string.Format(effectiveTemplate, safeKey)
                : effectiveTemplate;

            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                Util.OpenLink(url);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[GiveMeYourLog] 開啟瀏覽器失敗");
        }
    }

    internal static void OpenProfileUrl(Configuration cfg, string playerName, string worldName)
    {
        try
        {
            var cleanName = playerName.Trim();
            var cleanWorld = worldName.Trim();
            if (string.IsNullOrEmpty(cleanName))
            {
                Util.OpenLink("https://ranking.xivtc.com/");
                return;
            }

            var template = string.IsNullOrWhiteSpace(cfg.ProfileUrlTemplate)
                ? Configuration.DefaultProfileUrlTemplate
                : cfg.ProfileUrlTemplate.Trim();

            var encName = Uri.EscapeDataString(cleanName);
            var encServer = Uri.EscapeDataString(cleanWorld);

            string url;
            if (string.IsNullOrEmpty(cleanWorld) &&
                template.Contains("&psrv={server}", StringComparison.OrdinalIgnoreCase))
            {
                url = template
                    .Replace("&psrv={server}", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("{name}", encName, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                url = template
                    .Replace("{name}", encName, StringComparison.OrdinalIgnoreCase)
                    .Replace("{server}", encServer, StringComparison.OrdinalIgnoreCase);
            }

            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                Util.OpenLink(url);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[GiveMeYourLog] 開啟個人成績單失敗");
        }
    }

    internal static string ResolveLeaderSlotJob(PfListingSnapshot s)
    {
        if (s.LeaderContentId != 0 && s.MemberClassJobs.TryGetValue(s.LeaderContentId, out var ljId))
        {
            var mapped = JobMap.FromClassJobId(ljId);
            if (!string.IsNullOrEmpty(mapped))
                return mapped;
        }
        if (s.OccupiedSlots <= 1 && s.JobHints.Count > 0)
            return s.JobHints[0];
        return "";
    }

    internal static void DrawPfMemberRankText(
        PfMemberRankResult res,
        string slotJobName,
        bool includeEncounterPrefix,
        bool inlineArrow)
    {
        var arrow = inlineArrow ? "→ " : "";

        if (res.DisplayedEntry == null)
        {
            var emptyMsg = res.HasMatchedEncounter ? "本本無紀錄" : "未上榜";
            TextColoredSafe(new Vector4(0.65f, 0.65f, 0.65f, 1f), $"{arrow}{emptyMsg}");
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                if (res.HasMatchedEncounter)
                    ImGui.TextUnformatted($"在目前招募副本「{res.MatchedEncounterLabel}」尚無公開紀錄。");
                else
                    ImGui.TextUnformatted("目前載入的排行資料中查無此玩家。");

                if (res.OverallBest != null)
                {
                    var ob = res.OverallBest;
                    ImGui.TextUnformatted($"其他副本最佳：{ob.EncounterLabel} {ob.Job} {(ob.Pr.HasValue ? $"PR{ob.Pr}" : $"#{ob.Rank}")} (rDPS {ob.Rdps:F0})");
                }
                ImGui.EndTooltip();
            }
            return;
        }

        var entry = res.DisplayedEntry;
        var prText = entry.Pr.HasValue ? $"PR{entry.Pr}" : $"#{entry.Rank}";
        string text;
        Vector4 color;

        if (res.IsFallbackOtherDuty)
        {
            text = $"{arrow}[其他] {entry.EncounterLabel} {entry.Job} {prText}";
            color = new Vector4(0.70f, 0.70f, 0.75f, 1f);
        }
        else if (res.IsUnmatchedDutyFallback)
        {
            text = includeEncounterPrefix
                ? $"{arrow}[最佳] {entry.EncounterLabel} {entry.Job} {prText}"
                : $"{arrow}{entry.Job} {prText}";
            color = GetPrColor(entry.Pr);
        }
        else
        {
            var altTag = res.IsAltJobInEncounter ? "(他職)" : "";
            text = includeEncounterPrefix
                ? $"{arrow}{entry.EncounterLabel} {entry.Job} {prText}{altTag}"
                : $"{arrow}{entry.Job} {prText}{altTag}";
            color = GetPrColor(entry.Pr);
        }

        TextColoredSafe(color, text);
        if (ImGui.IsItemHovered())
            DrawPfRankTooltip(res, slotJobName);
    }

    internal static void DrawPfRankTooltip(PfMemberRankResult res, string slotJobName)
    {
        var e = res.DisplayedEntry;
        if (e == null) return;

        ImGui.BeginTooltip();
        if (res.IsFallbackOtherDuty)
            TextColoredSafe(new Vector4(1.0f, 0.80f, 0.45f, 1f), $"「{res.MatchedEncounterLabel}」無公開紀錄，顯示全副本最佳：");
        else if (res.IsUnmatchedDutyFallback && !res.HasMatchedEncounter)
            TextColoredSafe(new Vector4(0.80f, 0.80f, 0.85f, 1f), "此招募無對應排行副本，顯示全副本最佳：");
        else if (res.HasMatchedEncounter)
            TextColoredSafe(new Vector4(0.50f, 0.88f, 1.0f, 1f), $"目前招募副本：{res.MatchedEncounterLabel}");

        ImGui.TextUnformatted($"{e.EncounterLabel} | {e.Job} | {(e.Pr.HasValue ? $"PR{e.Pr}" : "無PR")} ({(e.Rank > 0 ? $"#{e.Rank}/{e.SampleSize}" : "—")})");
        ImGui.TextUnformatted($"rDPS：{e.Rdps:F0}{(e.RdpsPct.HasValue ? $" ({e.RdpsPct.Value:F2}%)" : "")}{(e.Adps.HasValue ? $" | aDPS：{e.Adps.Value:F0}" : "")}");
        if (e.GcdUptime.HasValue || e.Deaths.HasValue)
            ImGui.TextUnformatted($"GCD%：{e.GcdUptime?.ToString("F1") ?? "—"}% | 死亡：{e.Deaths?.ToString() ?? "—"}");
        if (e.ClearTimeSeconds.HasValue)
        {
            var ts = TimeSpan.FromSeconds(e.ClearTimeSeconds.Value);
            ImGui.TextUnformatted($"通關時間：{(int)ts.TotalMinutes}:{ts.Seconds:D2}");
        }
        if (!string.IsNullOrEmpty(e.ReportCode))
            ImGui.TextUnformatted($"報告：{e.ReportCode}{(e.FightId.HasValue ? $" #{e.FightId}" : "")}");

        if (res.HasMatchedEncounter && res.AllInEncounter.Count > 1)
        {
            ImGui.Separator();
            var jobsLine = string.Join(" / ", res.AllInEncounter
                .Take(6)
                .Select(x => $"{x.Job} {(x.Pr.HasValue ? $"PR{x.Pr}" : $"#{x.Rank}")}"));
            ImGui.TextUnformatted($"該本多職業：{jobsLine}");
        }

        if (res.HasMatchedEncounter && !string.IsNullOrEmpty(slotJobName) &&
            res.SameJobInEncounter == null && res.BestInEncounter != null)
        {
            TextColoredSafe(new Vector4(0.95f, 0.80f, 0.45f, 1f),
                $"目前槽位職業 [{slotJobName}] 在本副本尚無通關紀錄。");
        }
        else if (res.HasMatchedEncounter && res.SameJobInEncounter != null && res.SameJobInEncounter != e)
        {
            var sj = res.SameJobInEncounter;
            ImGui.TextUnformatted($"同職({sj.Job})：{(sj.Pr.HasValue ? $"PR{sj.Pr}" : $"#{sj.Rank}")} (rDPS {sj.Rdps:F0})");
        }

        if (res.OverallBest != null && res.OverallBest != e)
        {
            var ob = res.OverallBest;
            ImGui.Separator();
            ImGui.TextUnformatted($"全副本最佳：{ob.EncounterLabel} {ob.Job} {(ob.Pr.HasValue ? $"PR{ob.Pr}" : $"#{ob.Rank}")}");
        }

        ImGui.EndTooltip();
    }

    private static string GetRankModeShortLabel(PfRankDisplayMode mode) => mode switch
    {
        PfRankDisplayMode.DutyBest => "該副本最佳",
        PfRankDisplayMode.DutyPreferSameJob => "該副本優先同職",
        PfRankDisplayMode.DutyFallbackAll => "該副本(無補全本)",
        PfRankDisplayMode.OverallBest => "全副本最佳",
        _ => "該副本最佳",
    };

    private static string GetRankModeMenuLabel(PfRankDisplayMode mode) => mode switch
    {
        PfRankDisplayMode.DutyBest => "該招募副本最佳（無顯示無紀錄）",
        PfRankDisplayMode.DutyPreferSameJob => "該招募副本優先同職",
        PfRankDisplayMode.DutyFallbackAll => "該招募副本（無則補全本最佳）",
        PfRankDisplayMode.OverallBest => "全副本最佳（舊版模式）",
        _ => "該招募副本最佳",
    };

    private static string GetRankModeTooltip(PfRankDisplayMode mode) => mode switch
    {
        PfRankDisplayMode.DutyBest => "房主與隊員皆顯示目前招募副本的最高戰績；未通關該副本則顯示「本本無紀錄」。",
        PfRankDisplayMode.DutyPreferSameJob => "優先顯示該成員目前招募槽位職業在該副本的戰績；無同職紀錄則改顯示該本最佳並標記 (他職)。",
        PfRankDisplayMode.DutyFallbackAll => "優先顯示目前招募副本戰績；若該成員尚未通關，改以灰色 [其他] 顯示全副本最佳。",
        PfRankDisplayMode.OverallBest => "忽略目前招募副本，直接取該玩家在所有 30 個副本中的最高 PR。",
        _ => "",
    };
}
