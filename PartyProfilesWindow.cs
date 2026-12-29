using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace GiveMeYourLog;

/// <summary>
/// 獨立視窗：將招募團或目前隊伍的每位成員分開列出，
/// 在招募模式下優先顯示「該招募副本」的對應成績資料（房主與非房主皆適用），並支援逐人查詢個人成績單。
/// </summary>
public sealed class PartyProfilesWindow : Window
{
    private const string BatchConfirmPopupId = "ConfirmBatchOpenProfiles###MyRankingBatchConfirm";

    private sealed class ProfileRow
    {
        public string RoleLabel { get; init; } = "";
        public string SlotJobName { get; init; } = "";
        public string Name { get; init; } = "";
        public string World { get; init; } = "";
        public ulong ContentId { get; init; }
        public bool IsResolved { get; init; } = true;
        public bool IsLeader { get; init; }
        public bool IsSelf { get; init; }
        public PfMemberRankResult? TargetResult { get; init; }
        public RankingEntry? BestSavage { get; init; }
        public RankingEntry? BestUltimate { get; init; }
        public RankingEntry? BestOther { get; init; }
        public RankingEntry? BestOverall { get; init; }
        public int EntryCount { get; init; }
    }

    private readonly XivtcRankingClient _ranking;
    private readonly PartyFinderService _pfService;
    private readonly LocalCidCache _cidCache;
    private readonly CharaCardResolver _cardResolver;
    private readonly Action<string, string, string, string> _openManualSearch;

    private string _pfListingKey = "";
    private bool _isCurrentPartyMode;
    private List<(string Name, string World)> _pendingBatchUrls = [];

    public PartyProfilesWindow(
        XivtcRankingClient ranking,
        PartyFinderService pfService,
        LocalCidCache cidCache,
        CharaCardResolver cardResolver,
        Action<string, string, string, string> openManualSearch)
        : base("GiveMeYourLog - 成員個人成績單###GiveMeYourLogProfiles")
    {
        _ranking = ranking;
        _pfService = pfService;
        _cidCache = cidCache;
        _cardResolver = cardResolver;
        _openManualSearch = openManualSearch;
        Size = new Vector2(1080, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenForPfListing(string listingKey)
    {
        _isCurrentPartyMode = false;
        _pfListingKey = listingKey;
        IsOpen = true;
    }

    public void OpenForCurrentParty()
    {
        _isCurrentPartyMode = true;
        _pfListingKey = "";
        IsOpen = true;
    }

    public override void Draw()
    {
        var cfg = Plugin.Configuration;
        var rows = new List<ProfileRow>();
        var unresolvedCids = new List<ulong>();
        EncounterMeta? matchedEnc = null;
        string headerTitle;
        string headerSub;

        if (_isCurrentPartyMode)
        {
            headerTitle = "目前隊伍成員";
            headerSub = Plugin.PartyList.Length > 0
                ? $"共 {Plugin.PartyList.Length} 位成員"
                : "目前不在隊伍中（僅顯示自身）";
            rows = BuildCurrentPartyRows();
        }
        else
        {
            var snap = _pfService.GetSnapshots().FirstOrDefault(s => s.Key == _pfListingKey);
            if (snap == null)
            {
                ImGui.TextUnformatted("找不到該筆招募資料（可能已清除快照或招募已下架）。");
                if (ImGui.Button("改看目前隊伍"))
                    OpenForCurrentParty();
                return;
            }

            matchedEnc = _ranking.ResolveEncounterForPf(snap);
            var duty = string.IsNullOrEmpty(snap.DutyName) ? "(未標註副本)" : snap.DutyName;
            headerTitle = $"[{snap.PfCategory}] {duty}";
            var slotText = snap.TotalSlots > 0 ? $"{snap.OccupiedSlots}/{snap.TotalSlots}" : $"{snap.OccupiedSlots}";
            var matchText = matchedEnc != null ? $" | 對應排行：{matchedEnc.Label}" : " | 對應排行：無對應副本";
            headerSub = $"房主：{snap.LeaderName}{(string.IsNullOrEmpty(snap.LeaderWorld) ? "" : $" ({snap.LeaderWorld})")} | 人數：{slotText}{matchText}";
            (rows, unresolvedCids) = BuildPfListingRows(snap, matchedEnc, cfg.PfRankMode);
        }

        ImGui.TextUnformatted(headerTitle);
        MainWindow.TextColoredSafe(new Vector4(0.75f, 0.80f, 0.88f, 1f), headerSub);

        var openablePlayers = rows
            .Where(r => r.IsResolved && !string.IsNullOrWhiteSpace(r.Name))
            .Select(r => (r.Name, r.World))
            .ToList();

        ImGui.Spacing();
        if (openablePlayers.Count == 0)
        {
            ImGui.BeginDisabled();
            ImGui.Button("批次開啟已辨識網頁 (0)");
            ImGui.EndDisabled();
        }
        else
        {
            if (ImGui.Button($"批次開啟已辨識網頁 ({openablePlayers.Count})"))
            {
                if (openablePlayers.Count <= 3)
                {
                    foreach (var (name, world) in openablePlayers)
                        MainWindow.OpenProfileUrl(cfg, name, world);
                }
                else
                {
                    _pendingBatchUrls = openablePlayers;
                    ImGui.OpenPopup(BatchConfirmPopupId);
                }
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted($"以瀏覽器一次開啟 {openablePlayers.Count} 位已辨識成員的 xivtc 個人成績單分頁。");
                ImGui.EndTooltip();
            }
        }

        if (!_isCurrentPartyMode && unresolvedCids.Count > 0)
        {
            ImGui.SameLine();
            if (ImGui.Button($"解析未辨識成員 ({unresolvedCids.Count})"))
                _cardResolver.EnqueueListing(_pfListingKey, unresolvedCids);
        }

        if (_cardResolver.IsBusy)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted($"| {_cardResolver.GlobalStatus}");
            ImGui.SameLine();
            if (ImGui.SmallButton("取消佇列"))
                _cardResolver.CancelAll();
        }

        DrawBatchConfirmModal(cfg);
        ImGui.Separator();

        var showTargetCol = !_isCurrentPartyMode && matchedEnc != null;
        var colCount = showTargetCol ? 8 : 7;

        var style = ImGui.GetStyle();
        var actionColWidth = ImGui.CalcTextSize("開成績單內建查詢").X
                           + style.FramePadding.X * 4f
                           + style.ItemSpacing.X
                           + style.CellPadding.X * 2f
                           + 10f;

        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("ProfilesDetailTable_v2", colCount, flags)) return;

        ImGui.TableSetupColumn("身分 / 職業", ImGuiTableColumnFlags.WidthStretch, 0.85f);
        ImGui.TableSetupColumn("玩家 (伺服器)", ImGuiTableColumnFlags.WidthStretch, 1.35f);
        if (showTargetCol)
            ImGui.TableSetupColumn($"該副本：{matchedEnc!.Label}", ImGuiTableColumnFlags.WidthStretch, 1.10f);
        ImGui.TableSetupColumn("零式最佳", ImGuiTableColumnFlags.WidthStretch, 1.00f);
        ImGui.TableSetupColumn("絕境戰最佳", ImGuiTableColumnFlags.WidthStretch, 1.10f);
        ImGui.TableSetupColumn("滅 / 極幻", ImGuiTableColumnFlags.WidthStretch, 1.15f);
        ImGui.TableSetupColumn("最高戰績", ImGuiTableColumnFlags.WidthStretch, 1.15f);
        ImGui.TableSetupColumn("個人查詢", ImGuiTableColumnFlags.WidthFixed, actionColWidth);
        ImGui.TableHeadersRow();

        var focusKey = matchedEnc?.Key ?? "";
        var focusLabel = matchedEnc?.Label ?? "";

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            ImGui.PushID($"prof_{i}");
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            if (r.IsLeader)
                MainWindow.TextColoredSafe(new Vector4(1.0f, 0.85f, 0.35f, 1f), r.RoleLabel);
            else if (r.IsSelf)
                MainWindow.TextColoredSafe(new Vector4(0.45f, 1.0f, 0.65f, 1f), r.RoleLabel);
            else
                ImGui.TextUnformatted(r.RoleLabel);

            ImGui.TableNextColumn();
            if (r.IsResolved)
            {
                var worldText = string.IsNullOrEmpty(r.World) ? "" : $" ({r.World})";
                ImGui.TextUnformatted($"{r.Name}{worldText}");
                if (r.EntryCount > 0)
                {
                    ImGui.SameLine();
                    MainWindow.TextColoredSafe(new Vector4(0.65f, 0.65f, 0.65f, 1f), $"[{r.EntryCount}筆]");
                }
            }
            else
            {
                MainWindow.TextColoredSafe(new Vector4(1.0f, 0.82f, 0.45f, 1f), $"未知成員 (CID尾碼 {r.ContentId % 100000})");
            }

            if (showTargetCol)
                DrawTargetEncounterCell(r);

            DrawCompactBestCell(r.BestSavage);
            DrawCompactBestCell(r.BestUltimate);
            DrawCompactBestCell(r.BestOther);

            if (!r.IsResolved)
                DrawCompactBestCell(null, "待解析");
            else
                DrawCompactBestCell(r.BestOverall, "未上榜");

            ImGui.TableNextColumn();
            if (r.IsResolved)
            {
                if (ImGui.SmallButton("開成績單"))
                    MainWindow.OpenProfileUrl(cfg, r.Name, r.World);
                ImGui.SameLine();
                if (ImGui.SmallButton("內建查詢"))
                    _openManualSearch(r.Name, r.World, focusKey, focusLabel);
            }
            else if (r.ContentId >= PartyFinderService.MinValidContentId)
            {
                if (ImGui.SmallButton("解析此人"))
                    _cardResolver.EnqueueListing(_pfListingKey, [r.ContentId]);
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private static void DrawTargetEncounterCell(ProfileRow r)
    {
        ImGui.TableNextColumn();
        if (!r.IsResolved)
        {
            MainWindow.TextColoredSafe(new Vector4(0.65f, 0.65f, 0.65f, 1f), "待解析");
            return;
        }

        var res = r.TargetResult;
        if (res == null || res.BestInEncounter == null)
        {
            MainWindow.TextColoredSafe(new Vector4(0.65f, 0.65f, 0.65f, 1f), "該副本無紀錄");
            if (ImGui.IsItemHovered() && res != null)
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted($"在「{res.MatchedEncounterLabel}」尚無公開紀錄。");
                if (res.OverallBest != null)
                {
                    var ob = res.OverallBest;
                    ImGui.TextUnformatted($"其他副本最佳：{ob.EncounterLabel} {ob.Job} {(ob.Pr.HasValue ? $"PR{ob.Pr}" : $"#{ob.Rank}")}");
                }
                ImGui.EndTooltip();
            }
            return;
        }

        var primary = res.DisplayedEntry != null && !res.IsFallbackOtherDuty
            ? res.DisplayedEntry
            : res.BestInEncounter;

        var prText = primary.Pr.HasValue ? $"PR{primary.Pr}" : $"#{primary.Rank}";
        MainWindow.TextColoredSafe(
            MainWindow.GetPrColor(primary.Pr),
            $"{primary.Job} {prText}{(res.IsAltJobInEncounter ? "(他職)" : "")}");
        if (ImGui.IsItemHovered())
            MainWindow.DrawPfRankTooltip(res, r.SlotJobName);

        // 若該成員同時有其他同職紀錄（與目前顯示的不同），一併列出方便比對
        if (res.SameJobInEncounter != null && res.SameJobInEncounter != primary)
        {
            var sj = res.SameJobInEncounter;
            MainWindow.TextColoredSafe(new Vector4(0.75f, 0.85f, 0.95f, 1f),
                $"同職：{sj.Job} {(sj.Pr.HasValue ? $"PR{sj.Pr}" : $"#{sj.Rank}")}");
        }
        else if (res.BestInEncounter != primary)
        {
            var bi = res.BestInEncounter;
            MainWindow.TextColoredSafe(new Vector4(0.75f, 0.85f, 0.95f, 1f),
                $"該副本最佳：{bi.Job} {(bi.Pr.HasValue ? $"PR{bi.Pr}" : $"#{bi.Rank}")}");
        }
    }

    private void DrawBatchConfirmModal(Configuration cfg)
    {
        var open = true;
        if (ImGui.BeginPopupModal(BatchConfirmPopupId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted($"即將在瀏覽器開啟 {_pendingBatchUrls.Count} 個個人成績單分頁，確定嗎？");
            ImGui.Spacing();
            foreach (var (name, world) in _pendingBatchUrls)
            {
                var w = string.IsNullOrEmpty(world) ? "" : $" ({world})";
                ImGui.BulletText($"{name}{w}");
            }
            ImGui.Spacing();
            if (ImGui.Button("確定開啟"))
            {
                foreach (var (name, world) in _pendingBatchUrls)
                    MainWindow.OpenProfileUrl(cfg, name, world);
                _pendingBatchUrls.Clear();
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("取消"))
            {
                _pendingBatchUrls.Clear();
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
    }

    private static void DrawCompactBestCell(RankingEntry? entry, string emptyText = "—")
    {
        ImGui.TableNextColumn();
        if (entry == null)
        {
            MainWindow.TextColoredSafe(new Vector4(0.55f, 0.55f, 0.55f, 1f), emptyText);
            return;
        }

        var encLabel = string.IsNullOrWhiteSpace(entry.EncounterLabel) ? entry.EncounterKey : entry.EncounterLabel;
        var prText = entry.Pr.HasValue ? $"PR{entry.Pr}" : $"#{entry.Rank}";

        ImGui.BeginGroup();
        MainWindow.TextColoredSafe(new Vector4(0.84f, 0.89f, 0.96f, 1f), encLabel);
        MainWindow.TextColoredSafe(MainWindow.GetPrColor(entry.Pr), $"{entry.Job} {prText}");
        ImGui.EndGroup();

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            MainWindow.TextColoredSafe(new Vector4(0.50f, 0.88f, 1.0f, 1f), encLabel);
            ImGui.TextUnformatted($"{entry.Job} | {(entry.Pr.HasValue ? $"PR{entry.Pr}" : "無PR")} ({(entry.Rank > 0 ? $"#{entry.Rank}/{entry.SampleSize}" : "—")})");
            ImGui.TextUnformatted($"rDPS：{entry.Rdps:F0}{(entry.RdpsPct.HasValue ? $" ({entry.RdpsPct.Value:F2}%)" : "")}");
            if (entry.Adps.HasValue) ImGui.TextUnformatted($"aDPS：{entry.Adps.Value:F0}");
            if (entry.GcdUptime.HasValue) ImGui.TextUnformatted($"GCD%：{entry.GcdUptime.Value:F1}%");
            if (entry.Deaths.HasValue) ImGui.TextUnformatted($"死亡：{entry.Deaths.Value}");
            if (entry.ClearTimeSeconds.HasValue)
            {
                var ts = TimeSpan.FromSeconds(entry.ClearTimeSeconds.Value);
                ImGui.TextUnformatted($"通關時間：{(int)ts.TotalMinutes}:{ts.Seconds:D2}");
            }
            if (!string.IsNullOrEmpty(entry.ReportCode))
                ImGui.TextUnformatted($"報告：{entry.ReportCode}{(entry.FightId.HasValue ? $" #{entry.FightId}" : "")}");
            ImGui.EndTooltip();
        }
    }

    private (List<ProfileRow> Rows, List<ulong> Unresolved) BuildPfListingRows(
        PfListingSnapshot snap,
        EncounterMeta? matchedEnc,
        PfRankDisplayMode mode)
    {
        var rows = new List<ProfileRow>();
        var unresolved = new List<ulong>();

        var leaderEntries = _ranking.Query(snap.LeaderName, snap.LeaderWorld, "全部");
        var leaderSlotJob = MainWindow.ResolveLeaderSlotJob(snap);
        var leaderRole = string.IsNullOrEmpty(leaderSlotJob) ? "★ 房主" : $"★ 房主/{leaderSlotJob}";
        var leaderTarget = _ranking.QueryForPfMember(snap.LeaderName, snap.LeaderWorld, matchedEnc, leaderSlotJob, mode);
        rows.Add(CreateResolvedRow(leaderRole, leaderSlotJob, snap.LeaderName, snap.LeaderWorld, snap.LeaderContentId, leaderEntries, leaderTarget, isLeader: true, isSelf: false));

        foreach (var cid in snap.OtherContentIds)
        {
            var jobName = snap.MemberClassJobs.TryGetValue(cid, out var jId) ? JobMap.FromClassJobId(jId) : "";
            var role = string.IsNullOrEmpty(jobName) ? "隊員" : jobName;

            if (_cidCache.TryGet(cid, out var player))
            {
                var entries = _ranking.Query(player.Name, player.World, "全部");
                var targetRes = _ranking.QueryForPfMember(player.Name, player.World, matchedEnc, jobName, mode);
                rows.Add(CreateResolvedRow(role, jobName, player.Name, player.World, cid, entries, targetRes, isLeader: false, isSelf: false));
            }
            else
            {
                unresolved.Add(cid);
                rows.Add(new ProfileRow
                {
                    RoleLabel = role,
                    SlotJobName = jobName,
                    ContentId = cid,
                    IsResolved = false,
                });
            }
        }

        return (rows, unresolved);
    }

    private List<ProfileRow> BuildCurrentPartyRows()
    {
        var rows = new List<ProfileRow>();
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
                var isSelf = !string.IsNullOrEmpty(localName)
                          && name == localName
                          && (string.IsNullOrEmpty(world) || world == localWorld);
                var role = isSelf ? $"★ {job}" : job;
                var entries = _ranking.Query(name, world, "全部");
                rows.Add(CreateResolvedRow(role, job, name, world, cid, entries, null, isLeader: false, isSelf: isSelf));
            }
        }
        else if (local != null)
        {
            var job = JobMap.FromClassJobId(local.ClassJob.RowId);
            var entries = _ranking.Query(localName, localWorld, "全部");
            rows.Add(CreateResolvedRow($"★ {job}", job, localName, localWorld, 0, entries, null, isLeader: false, isSelf: true));
        }

        return rows;
    }

    private static ProfileRow CreateResolvedRow(
        string role,
        string slotJobName,
        string name,
        string world,
        ulong cid,
        List<RankingEntry> entries,
        PfMemberRankResult? targetResult,
        bool isLeader,
        bool isSelf)
    {
        var bestSavage = entries.FirstOrDefault(e => e.Category == "零式");
        var bestUltimate = entries.FirstOrDefault(e => e.Category == "絕境戰");
        var bestOther = entries.FirstOrDefault(e => e.Category == "滅" || e.Category == "極 / 幻");
        return new ProfileRow
        {
            RoleLabel = role,
            SlotJobName = slotJobName,
            Name = name,
            World = world,
            ContentId = cid,
            IsResolved = true,
            IsLeader = isLeader,
            IsSelf = isSelf,
            TargetResult = targetResult,
            BestSavage = bestSavage,
            BestUltimate = bestUltimate,
            BestOther = bestOther,
            BestOverall = entries.FirstOrDefault(),
            EntryCount = entries.Count,
        };
    }
}
