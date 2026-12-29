using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace GiveMeYourLog;

/// <summary>
/// 監聽遊戲已收到的招募列表，並在玩家點開招募詳情（LookingForGroupDetail）時
/// 被動讀取 AgentLookingForGroup.LastViewedListing 的 _memberContentIds 與 _jobs（零額外封包）。
/// </summary>
public sealed class PartyFinderService : IDisposable
{
    private const string DetailAddonName = "LookingForGroupDetail";
    // 正式服 64-bit ContentId 高位元非零（例如 TC 為 0x0040_xxxx_xxxx_xxxx）；可排除像 185297574432 這類異常殘留值
    internal const ulong MinValidContentId = 0x0001_0000_0000_0000UL;
    private static readonly TimeSpan DetailPollInterval = TimeSpan.FromMilliseconds(250);

    private readonly LocalCidCache _cidCache;
    private readonly ConcurrentDictionary<string, PfListingSnapshot> _listings = new(StringComparer.Ordinal);
    private volatile object? _lastRawListing;
    private volatile object? _lastMultiListing;

    private bool _offsetsInitialized;
    private bool _offsetsValid;
    private int _offLastViewed = -1;
    private int _offListingId = -1;
    private int _offLeaderCid = -1;
    private int _offDutyId = -1;
    private int _offHomeWorld = -1;
    private int _offWorld = -1;
    private int _offTotalSlots = -1;
    private int _offSlotsFilled = -1;
    private int _offIsAlliance = -1;
    private int _offNumberOfParties = -1;
    private int _offMemberCids = -1;
    private int _memberCidsLen;
    private int _offJobs = -1;
    private int _jobsLen;
    private int _offLeaderName = -1;
    private int _leaderNameLen;
    private int _offComment = -1;
    private int _commentLen;

    private DateTime _nextPollUtc = DateTime.MinValue;
    private string _lastDetailSignature = "";
    private bool _disposed;

    public uint LastViewedListingId { get; private set; }
    public string LastDetailStatus { get; private set; } = "尚未點開招募詳情（在遊戲 PF 點一下多人招募即可自動讀取隊員 CID）";
    public int CapturedCount => _listings.Count;

    public PartyFinderService(LocalCidCache cidCache)
    {
        _cidCache = cidCache;
        InitDetailOffsets();
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, DetailAddonName, OnDetailAddonEvent);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, DetailAddonName, OnDetailAddonEvent);
        Plugin.Framework.Update += OnFrameworkUpdate;
    }

    private void InitDetailOffsets()
    {
        if (_offsetsInitialized) return;
        _offsetsInitialized = true;

        try
        {
            var agentType = typeof(AgentLookingForGroup);
            var lastViewedField = agentType.GetField("LastViewedListing", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (lastViewedField == null)
            {
                Plugin.Log.Warning("[GiveMeYourLog][PFDetail] 找不到 AgentLookingForGroup.LastViewedListing 欄位。");
                return;
            }

            var detailType = lastViewedField.FieldType;
            _offLastViewed = GetFieldOffset(lastViewedField);
            _offListingId = GetFieldOffset(detailType, "ListingId");
            _offLeaderCid = GetFieldOffset(detailType, "LeaderContentId");
            _offDutyId = GetFieldOffset(detailType, "DutyId");
            _offHomeWorld = GetFieldOffset(detailType, "HomeWorld");
            _offWorld = GetFieldOffset(detailType, "World");
            _offTotalSlots = GetFieldOffset(detailType, "TotalSlots");
            _offSlotsFilled = GetFieldOffset(detailType, "SlotsFilled");
            _offIsAlliance = GetFieldOffset(detailType, "IsAlliance");
            _offNumberOfParties = GetFieldOffset(detailType, "NumberOfParties");

            (_offMemberCids, _memberCidsLen) = GetFixedArrayInfo(detailType, "_memberContentIds", typeof(ulong));
            (_offJobs, _jobsLen) = GetFixedArrayInfo(detailType, "_jobs", typeof(byte));
            (_offLeaderName, _leaderNameLen) = GetFixedArrayInfo(detailType, "_leader", typeof(byte));
            (_offComment, _commentLen) = GetFixedArrayInfo(detailType, "_comment", typeof(byte));

            _offsetsValid = _offLastViewed >= 0
                         && _offListingId >= 0
                         && _offLeaderCid >= 0
                         && _offMemberCids >= 0
                         && _memberCidsLen > 0;

            Plugin.Log.Information(
                $"[GiveMeYourLog][PFDetail] 偏移初始化={_offsetsValid} (LastViewed={_offLastViewed}, ListingId={_offListingId}, LeaderCid={_offLeaderCid}, MemberCids={_offMemberCids}[{_memberCidsLen}], Jobs={_offJobs}[{_jobsLen}], Slots={_offSlotsFilled}/{_offTotalSlots})");
        }
        catch (Exception ex)
        {
            _offsetsValid = false;
            Plugin.Log.Warning(ex, "[GiveMeYourLog][PFDetail] 初始化 LastViewedListing 偏移失敗");
        }
    }

    private static int GetFieldOffset(Type type, string fieldName)
    {
        var f = type.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return f == null ? -1 : GetFieldOffset(f);
    }

    private static int GetFieldOffset(FieldInfo field)
    {
        var attr = field.GetCustomAttribute<FieldOffsetAttribute>();
        return attr?.Value ?? -1;
    }

    private static (int Offset, int Length) GetFixedArrayInfo(Type type, string fieldName, Type expectedElem)
    {
        var f = type.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) return (-1, 0);

        var offset = GetFieldOffset(f);
        if (offset < 0) return (-1, 0);

        var ft = f.FieldType;
        if (!ft.IsGenericType || !ft.Name.StartsWith("FixedSizeArray", StringComparison.Ordinal))
            return (-1, 0);

        var args = ft.GetGenericArguments();
        if (args.Length != 1 || args[0] != expectedElem)
            return (-1, 0);

        var numPart = ft.Name["FixedSizeArray".Length..];
        var tickIdx = numPart.IndexOf('`');
        if (tickIdx > 0) numPart = numPart[..tickIdx];

        return int.TryParse(numPart, out var len) && len > 0 ? (offset, len) : (-1, 0);
    }

    private void OnDetailAddonEvent(AddonEvent type, AddonArgs args)
    {
        if (_disposed) return;
        ReadLastViewedListing(forceLog: true);
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (_disposed) return;
        var now = DateTime.UtcNow;
        if (now < _nextPollUtc) return;
        _nextPollUtc = now + DetailPollInterval;

        ReadLastViewedListing(forceLog: false);
    }

    public unsafe bool ReadLastViewedListing(bool forceLog = false)
    {
        if (!_offsetsValid)
        {
            if (forceLog)
                LastDetailStatus = "LastViewedListing 偏移未就緒，請開 /xllog 搜尋 [PFDetail]";
            return false;
        }

        try
        {
            var agent = AgentLookingForGroup.Instance();
            if (agent == null) return false;

            var detailPtr = (byte*)agent + _offLastViewed;
            var listingId = *(uint*)(detailPtr + _offListingId);
            if (listingId == 0)
            {
                if (forceLog)
                    LastDetailStatus = "目前尚未點開任何招募詳情（ListingId=0）";
                return false;
            }

            var leaderCid = *(ulong*)(detailPtr + _offLeaderCid);
            var totalSlots = _offTotalSlots >= 0 ? *(byte*)(detailPtr + _offTotalSlots) : (byte)0;
            var slotsFilled = _offSlotsFilled >= 0 ? *(byte*)(detailPtr + _offSlotsFilled) : (byte)0;
            var isAlliance = _offIsAlliance >= 0 && *(byte*)(detailPtr + _offIsAlliance) != 0;
            var numParties = _offNumberOfParties >= 0 ? *(byte*)(detailPtr + _offNumberOfParties) : (byte)1;

            // 限制只讀取有效槽位範圍，避免讀到 8 人團後面未清除的殘留資料（indices 8..47）
            var effectiveSlotLimit = _memberCidsLen;
            if (totalSlots > 0)
            {
                var parties = (isAlliance && numParties > 1 && totalSlots <= 8) ? numParties : 1;
                effectiveSlotLimit = Math.Min(Math.Max((int)totalSlots, (int)slotsFilled) * parties, _memberCidsLen);
            }
            else if (slotsFilled > 0)
            {
                effectiveSlotLimit = Math.Min(Math.Max((int)slotsFilled, 8), _memberCidsLen);
            }

            var memberPtr = detailPtr + _offMemberCids;
            var jobsPtr = _offJobs >= 0 ? detailPtr + _offJobs : null;

            var rawNonZeroCount = 0;
            var skippedOutOfRange = 0;
            var skippedAbnormal = 0;
            var seenCids = new HashSet<ulong>();
            var memberJobs = new Dictionary<ulong, uint>();
            var slotDiag = new List<string>();
            var withJobCids = new List<ulong>();
            var withoutJobCids = new List<ulong>();

            for (var i = 0; i < _memberCidsLen; i++)
            {
                var cid = *(ulong*)(memberPtr + i * sizeof(ulong));
                var jobId = (jobsPtr != null && i < _jobsLen) ? *(byte*)(jobsPtr + i) : (byte)0;

                if (cid == 0)
                    continue;

                if (i >= effectiveSlotLimit)
                {
                    skippedOutOfRange++;
                    continue;
                }

                if (cid < MinValidContentId)
                {
                    skippedAbnormal++;
                    continue;
                }

                rawNonZeroCount++;
                if (jobId > 0)
                    memberJobs[cid] = jobId;

                if (slotDiag.Count < 16)
                    slotDiag.Add($"#{i}:{cid}(job={jobId})");

                if (cid != leaderCid && seenCids.Add(cid))
                {
                    if (jobId > 0)
                        withJobCids.Add(cid);
                    else
                        withoutJobCids.Add(cid);
                }
            }

            // 優先保留有職業 ID 的槽位；若 SlotsFilled 已知，僅用 job=0 補齊尚缺的人數，避免殘留值混入
            var otherCids = new List<ulong>(withJobCids);
            var expectedOthers = slotsFilled > 0 ? Math.Max(0, (int)slotsFilled - 1) : int.MaxValue;
            foreach (var cid in withoutJobCids)
            {
                if (otherCids.Count >= expectedOthers)
                    break;
                otherCids.Add(cid);
            }

            var sig = $"{listingId}|{leaderCid}|{slotsFilled}|{totalSlots}|{string.Join(",", otherCids)}|{string.Join(",", memberJobs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"))}";
            var changed = sig != _lastDetailSignature;
            if (!changed && !forceLog)
                return false;

            _lastDetailSignature = sig;
            LastViewedListingId = listingId;

            var snapKey = $"id:{listingId}";
            var dutyId = _offDutyId >= 0 ? *(ushort*)(detailPtr + _offDutyId) : (ushort)0;
            var homeWorldId = _offHomeWorld >= 0 ? *(ushort*)(detailPtr + _offHomeWorld) : (ushort)0;
            var worldId = _offWorld >= 0 ? *(ushort*)(detailPtr + _offWorld) : (ushort)0;
            var leaderName = _offLeaderName >= 0 ? ReadFixedUtf8(detailPtr + _offLeaderName, _leaderNameLen) : "";
            var comment = _offComment >= 0 ? ReadFixedUtf8(detailPtr + _offComment, _commentLen) : "";

            var leaderWorld = ResolveWorldName(homeWorldId != 0 ? homeWorldId : worldId);
            if (leaderCid != 0 && !string.IsNullOrWhiteSpace(leaderName))
                _cidCache.Record(leaderCid, leaderName, leaderWorld);

            var (dutyName, isHighEnd, ctId, ctName) = ResolveDutyInfo(dutyId);
            var resolvedCategory = PfCategoryMap.Resolve("", ctName, ctId, isHighEnd, dutyName, comment);
            var nowUtc = DateTime.UtcNow;

            _listings.AddOrUpdate(
                snapKey,
                _ => new PfListingSnapshot
                {
                    Key = snapKey,
                    LeaderName = leaderName,
                    LeaderWorld = leaderWorld,
                    LeaderContentId = leaderCid,
                    DutyId = dutyId,
                    DutyName = dutyName,
                    Description = comment,
                    PfCategory = resolvedCategory,
                    RawCategory = "",
                    ContentTypeName = ctName,
                    ContentTypeId = ctId,
                    IsHighEndDuty = isHighEnd,
                    EncounterKeyGuess = EncounterMap.GuessKey(dutyName),
                    TotalSlots = totalSlots,
                    OccupiedSlots = slotsFilled > 0 ? Math.Max(1, (int)slotsFilled) : Math.Max(1, otherCids.Count + 1),
                    OtherContentIds = otherCids,
                    MemberClassJobs = memberJobs,
                    JobHints = BuildJobHintsFromMap(memberJobs),
                    HasDetailData = true,
                    DetailCapturedUtc = nowUtc,
                    LastSeenUtc = nowUtc,
                },
                (_, existing) => new PfListingSnapshot
                {
                    Key = existing.Key,
                    LeaderName = !string.IsNullOrWhiteSpace(existing.LeaderName) ? existing.LeaderName : leaderName,
                    LeaderWorld = !string.IsNullOrWhiteSpace(existing.LeaderWorld) ? existing.LeaderWorld : leaderWorld,
                    LeaderContentId = existing.LeaderContentId != 0 ? existing.LeaderContentId : leaderCid,
                    DutyId = existing.DutyId != 0 ? existing.DutyId : dutyId,
                    DutyName = !string.IsNullOrWhiteSpace(existing.DutyName) ? existing.DutyName : dutyName,
                    Description = !string.IsNullOrWhiteSpace(existing.Description) ? existing.Description : comment,
                    PfCategory = !string.IsNullOrWhiteSpace(existing.PfCategory) ? existing.PfCategory : resolvedCategory,
                    RawCategory = existing.RawCategory,
                    ContentTypeName = !string.IsNullOrWhiteSpace(existing.ContentTypeName) ? existing.ContentTypeName : ctName,
                    ContentTypeId = existing.ContentTypeId != 0 ? existing.ContentTypeId : ctId,
                    IsHighEndDuty = existing.IsHighEndDuty || isHighEnd,
                    EncounterKeyGuess = !string.IsNullOrWhiteSpace(existing.DutyName) ? existing.EncounterKeyGuess : EncounterMap.GuessKey(dutyName),
                    TotalSlots = totalSlots > 0 ? totalSlots : existing.TotalSlots,
                    OccupiedSlots = slotsFilled > 0 ? Math.Max(1, (int)slotsFilled) : Math.Max(1, Math.Max(existing.OccupiedSlots, otherCids.Count + 1)),
                    OtherContentIds = otherCids,
                    MemberClassJobs = memberJobs,
                    JobHints = existing.JobHints.Count > 0 ? existing.JobHints : BuildJobHintsFromMap(memberJobs),
                    HasDetailData = true,
                    DetailCapturedUtc = nowUtc,
                    LastSeenUtc = nowUtc,
                });

            var leaderLabel = string.IsNullOrWhiteSpace(leaderName) ? $"#{listingId}" : $"{leaderName} (#{listingId})";
            var filterNote = (skippedOutOfRange > 0 || skippedAbnormal > 0)
                ? $"（已過濾超範圍 {skippedOutOfRange}／異常 {skippedAbnormal}）"
                : "";
            LastDetailStatus = otherCids.Count > 0
                ? $"已讀取詳情 {leaderLabel}：{slotsFilled}/{totalSlots} 人，抓到非房主 CID {otherCids.Count} 個{filterNote}"
                : $"已讀取詳情 {leaderLabel}：{slotsFilled}/{totalSlots} 人，非空 CID 共 {rawNonZeroCount} 個（非房主 0 個）{filterNote}";

            if (changed || forceLog)
            {
                Plugin.Log.Information(
                    $"[GiveMeYourLog][PFDetail] Id={listingId}, Leader={leaderName}({leaderCid}), Slots={slotsFilled}/{totalSlots}, Limit={effectiveSlotLimit}, NonZero={rawNonZeroCount}, Others={otherCids.Count}, SkippedOOR={skippedOutOfRange}, SkippedBad={skippedAbnormal}, Samples=[{string.Join(", ", slotDiag)}]");
            }

            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[GiveMeYourLog][PFDetail] 讀取 LastViewedListing 失敗");
            return false;
        }
    }

    public void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        try
        {
            _lastRawListing = listing;

            var leaderName = ReadTextProperty(listing, "Name");
            if (string.IsNullOrWhiteSpace(leaderName))
                return;

            var leaderWorld = ReadRefNameProperty(listing, "HomeWorld", "World");
            var dutyId = (uint)ReadUInt64Property(listing, "RawDuty");
            var dutyRow = ReadRefRowObject(listing, "Duty", "ContentFinderCondition");
            var dutyName = dutyRow != null
                ? ExtractText(dutyRow.GetType().GetProperty("Name")?.GetValue(dutyRow))
                : ReadRefNameProperty(listing, "Duty", "ContentFinderCondition");

            var isHighEndDuty = ReadBoolMember(dutyRow, "HighEndDuty");
            var (contentTypeId, contentTypeName) = ReadContentTypeInfo(dutyRow);
            var rawCategory = ReadEnumOrStringProperty(listing, "Category", "DutyCategory");
            var description = ReadTextProperty(listing, "Description");

            var pfCategory = PfCategoryMap.Resolve(
                rawCategory,
                contentTypeName,
                contentTypeId,
                isHighEndDuty,
                dutyName,
                description);

            var leaderCid = ReadUInt64Property(listing, "ContentId", "OwnerContentId", "LeaderContentId");
            if (leaderCid != 0)
                _cidCache.Record(leaderCid, leaderName, leaderWorld);

            var idNum = ReadUInt64Property(listing, "Id", "ListingId");
            var snapKey = idNum != 0 ? $"id:{idNum}" : $"{leaderName}@{leaderWorld}@{dutyName}";

            var jobHints = ReadJobHints(listing);
            var totalSlots = (int)ReadUInt64Property(listing, "SlotsAvailable");
            var occupied = ReadOccupiedSlotsCount(listing, jobHints.Count, 0);

            if (occupied >= 2)
                _lastMultiListing = listing;

            var nowUtc = DateTime.UtcNow;
            _listings.AddOrUpdate(
                snapKey,
                _ => new PfListingSnapshot
                {
                    Key = snapKey,
                    LeaderName = leaderName,
                    LeaderWorld = leaderWorld,
                    LeaderContentId = leaderCid,
                    DutyId = dutyId,
                    DutyName = dutyName,
                    Description = description,
                    PfCategory = pfCategory,
                    RawCategory = rawCategory,
                    ContentTypeName = contentTypeName,
                    ContentTypeId = contentTypeId,
                    IsHighEndDuty = isHighEndDuty,
                    EncounterKeyGuess = EncounterMap.GuessKey(dutyName),
                    TotalSlots = totalSlots,
                    OccupiedSlots = Math.Max(1, occupied),
                    OtherContentIds = [],
                    MemberClassJobs = [],
                    JobHints = jobHints,
                    HasDetailData = false,
                    DetailCapturedUtc = null,
                    LastSeenUtc = nowUtc,
                },
                (_, existing) => new PfListingSnapshot
                {
                    Key = snapKey,
                    LeaderName = leaderName,
                    LeaderWorld = leaderWorld,
                    LeaderContentId = leaderCid != 0 ? leaderCid : existing.LeaderContentId,
                    DutyId = dutyId,
                    DutyName = dutyName,
                    Description = description,
                    PfCategory = pfCategory,
                    RawCategory = rawCategory,
                    ContentTypeName = contentTypeName,
                    ContentTypeId = contentTypeId,
                    IsHighEndDuty = isHighEndDuty,
                    EncounterKeyGuess = EncounterMap.GuessKey(dutyName),
                    TotalSlots = totalSlots > 0 ? totalSlots : existing.TotalSlots,
                    OccupiedSlots = occupied > 0 ? Math.Max(1, occupied) : Math.Max(1, existing.OtherContentIds.Count + 1),
                    // 保留已從 LastViewedListing 抓到的非房主 CID 與職業
                    OtherContentIds = existing.OtherContentIds,
                    MemberClassJobs = existing.MemberClassJobs,
                    JobHints = jobHints,
                    HasDetailData = existing.HasDetailData,
                    DetailCapturedUtc = existing.DetailCapturedUtc,
                    LastSeenUtc = nowUtc,
                });

            if (_listings.Count > 200)
            {
                var oldKeys = _listings
                    .OrderBy(kv => kv.Value.Key == $"id:{LastViewedListingId}" ? DateTime.MaxValue : kv.Value.LastSeenUtc)
                    .Take(_listings.Count - 140)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var k in oldKeys)
                    _listings.TryRemove(k, out _);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "[GiveMeYourLog] 解析 PF 項目失敗");
        }
    }

    public List<PfListingSnapshot> GetSnapshots()
    {
        var viewedKey = LastViewedListingId != 0 ? $"id:{LastViewedListingId}" : "";
        return _listings.Values
            .OrderByDescending(x => !string.IsNullOrEmpty(viewedKey) && x.Key == viewedKey)
            .ThenByDescending(x => x.HasDetailData)
            .ThenByDescending(x => x.LastSeenUtc)
            .ToList();
    }

    public void ClearSnapshots()
    {
        _listings.Clear();
        _lastDetailSignature = "";
        LastViewedListingId = 0;
        LastDetailStatus = "已清除快照，請在遊戲 PF 點開招募詳情重新讀取";
    }

    public unsafe void DumpDiagnosticsToLog()
    {
        var sb = new StringBuilder();
        var raw = _lastMultiListing ?? _lastRawListing;

        sb.AppendLine("=== LastViewedListing Live Values ===");
        sb.AppendLine($"  OffsetsValid: {_offsetsValid} (LastViewed={_offLastViewed}, ListingId={_offListingId}, LeaderCid={_offLeaderCid}, MemberCids={_offMemberCids}[{_memberCidsLen}], Jobs={_offJobs}[{_jobsLen}])");
        if (_offsetsValid)
        {
            try
            {
                var agent = AgentLookingForGroup.Instance();
                if (agent != null)
                {
                    var detailPtr = (byte*)agent + _offLastViewed;
                    var listingId = *(uint*)(detailPtr + _offListingId);
                    var leaderCid = *(ulong*)(detailPtr + _offLeaderCid);
                    var totalSlots = _offTotalSlots >= 0 ? *(byte*)(detailPtr + _offTotalSlots) : (byte)0;
                    var slotsFilled = _offSlotsFilled >= 0 ? *(byte*)(detailPtr + _offSlotsFilled) : (byte)0;
                    var leaderName = _offLeaderName >= 0 ? ReadFixedUtf8(detailPtr + _offLeaderName, _leaderNameLen) : "";
                    sb.AppendLine($"  ListingId={listingId}, Leader={leaderName} ({leaderCid}), Slots={slotsFilled}/{totalSlots}");

                    var isAlliance = _offIsAlliance >= 0 && *(byte*)(detailPtr + _offIsAlliance) != 0;
                    var numParties = _offNumberOfParties >= 0 ? *(byte*)(detailPtr + _offNumberOfParties) : (byte)1;
                    var limit = totalSlots > 0
                        ? Math.Min(Math.Max((int)totalSlots, (int)slotsFilled) * ((isAlliance && numParties > 1 && totalSlots <= 8) ? numParties : 1), _memberCidsLen)
                        : _memberCidsLen;
                    sb.AppendLine($"  IsAlliance={isAlliance}, NumberOfParties={numParties}, EffectiveLimit={limit}");

                    var memberPtr = detailPtr + _offMemberCids;
                    var jobsPtr = _offJobs >= 0 ? detailPtr + _offJobs : null;
                    for (var i = 0; i < _memberCidsLen; i++)
                    {
                        var cid = *(ulong*)(memberPtr + i * sizeof(ulong));
                        var jobId = (jobsPtr != null && i < _jobsLen) ? *(byte*)(jobsPtr + i) : (byte)0;
                        if (cid != 0 || jobId != 0)
                        {
                            var flags = new List<string>();
                            if (i >= limit) flags.Add("超出上限");
                            if (cid != 0 && cid < MinValidContentId) flags.Add("異常CID");
                            var tag = flags.Count > 0 ? $" [{string.Join(",", flags)}]" : "";
                            sb.AppendLine($"  Slot[{i}]: ContentId={cid} (0x{cid:X}), JobId={jobId}{tag}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  Live read error: {ex.Message}");
            }
        }

        if (raw == null)
        {
            sb.AppendLine("[PFDiag] 尚未收到任何 PF 項目，請先打開遊戲內招募板再執行一次。");
        }
        else
        {
            var type = raw.GetType();
            var label = _lastMultiListing != null ? "多人招募樣本" : "最新招募樣本";
            sb.AppendLine($"=== ({label}) {type.FullName} ===");

            sb.AppendLine("[Public Properties]");
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                string preview = "";
                try
                {
                    var val = p.GetValue(raw);
                    if (val == null) preview = "null";
                    else if (val is string s) preview = s.Length > 32 ? s[..32] + "..." : s;
                    else if (val is ValueType || val.GetType().IsEnum) preview = val.ToString() ?? "";
                    else if (val is ICollection col) preview = $"count={col.Count}";
                }
                catch { preview = "?"; }
                sb.AppendLine($"  {p.Name}: {p.PropertyType.Name}{(string.IsNullOrEmpty(preview) ? "" : $" = {preview}")}");
            }
        }

        sb.AppendLine("=== Loaded Encounters & Match Check ===");
        var loadedEncs = Plugin.LoadedEncountersForDiag();
        sb.AppendLine($"  LoadedCount={loadedEncs.Count}");
        foreach (var enc in loadedEncs.OrderBy(e => e.Category).ThenBy(e => e.Key))
            sb.AppendLine($"  [{enc.Category}] {enc.Key} | Raw='{enc.RawName}' | Label='{enc.Label}' | Zone={enc.ZoneId} Enc={enc.EncounterId} Diff={enc.Difficulty}");

        sb.AppendLine("  --- Recent PF Snapshots Match ---");
        foreach (var snap in GetSnapshots().Take(20))
        {
            var matched = EncounterMap.MatchEncounter(snap.DutyName, snap.DutyId, loadedEncs);
            var mText = matched != null ? $"{matched.Key} ({matched.Label})" : "(no match)";
            sb.AppendLine($"  [{snap.PfCategory}] Duty='{snap.DutyName}' (Id={snap.DutyId}) -> {mText}");
        }

        var outPath = System.IO.Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "pfdiag_dump.txt");
        try
        {
            System.IO.Directory.CreateDirectory(Plugin.PluginInterface.ConfigDirectory.FullName);
            System.IO.File.WriteAllText(outPath, sb.ToString());
            Plugin.Log.Information($"[GiveMeYourLog][PFDiag] 詳情與 PF 診斷已輸出至：{outPath}");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[GiveMeYourLog][PFDiag] 寫入 pfdiag_dump.txt 失敗");
        }
    }

    private static unsafe string ReadFixedUtf8(byte* ptr, int maxLen)
    {
        if (ptr == null || maxLen <= 0) return "";
        var len = 0;
        while (len < maxLen && ptr[len] != 0)
            len++;
        return len == 0 ? "" : Encoding.UTF8.GetString(ptr, len).Trim();
    }

    private static string ResolveWorldName(uint worldId)
    {
        if (worldId == 0) return "";
        try
        {
            var sheet = Plugin.DataManager.GetExcelSheet<World>();
            var row = sheet?.GetRowOrDefault(worldId);
            return row.HasValue ? row.Value.Name.ToString() : "";
        }
        catch
        {
            return "";
        }
    }

    private static (string Name, bool HighEnd, uint ContentTypeId, string ContentTypeName) ResolveDutyInfo(uint dutyId)
    {
        if (dutyId == 0) return ("", false, 0, "");
        try
        {
            var sheet = Plugin.DataManager.GetExcelSheet<ContentFinderCondition>();
            var row = sheet?.GetRowOrDefault(dutyId);
            if (!row.HasValue) return ("", false, 0, "");

            var c = row.Value;
            var name = c.Name.ToString();
            var highEnd = c.HighEndDuty;
            var ctId = c.ContentType.RowId;
            var ctName = c.ContentType.IsValid ? c.ContentType.Value.Name.ToString() : "";
            return (name, highEnd, ctId, ctName);
        }
        catch
        {
            return ("", false, 0, "");
        }
    }

    private static List<string> BuildJobHintsFromMap(Dictionary<ulong, uint> memberJobs)
    {
        var list = new List<string>();
        foreach (var jobId in memberJobs.Values)
        {
            var name = JobMap.FromClassJobId(jobId);
            if (!string.IsNullOrEmpty(name))
                list.Add(name);
        }
        return list;
    }

    private static string ReadTextProperty(object obj, params string[] names)
    {
        var prop = FindProp(obj.GetType(), names);
        if (prop == null) return "";
        return ExtractText(prop.GetValue(obj));
    }

    private static string ReadEnumOrStringProperty(object obj, params string[] names)
    {
        var prop = FindProp(obj.GetType(), names);
        if (prop == null) return "";
        var val = prop.GetValue(obj);
        return val?.ToString() ?? "";
    }

    private static object? ReadRefRowObject(object obj, params string[] names)
    {
        var prop = FindProp(obj.GetType(), names);
        if (prop == null) return null;
        var val = prop.GetValue(obj);
        if (val == null) return null;

        var vt = val.GetType();
        var isValidProp = vt.GetProperty("IsValid");
        if (isValidProp != null && isValidProp.PropertyType == typeof(bool) && !(bool)(isValidProp.GetValue(val) ?? false))
            return null;

        return vt.GetProperty("Value")?.GetValue(val);
    }

    private static (uint Id, string Name) ReadContentTypeInfo(object? dutyRow)
    {
        if (dutyRow == null) return (0, "");
        try
        {
            var ctProp = dutyRow.GetType().GetProperty("ContentType");
            var ctRef = ctProp?.GetValue(dutyRow);
            if (ctRef == null) return (0, "");

            var vt = ctRef.GetType();
            var rowId = (uint)ToUInt64(vt.GetProperty("RowId")?.GetValue(ctRef));
            var isValidProp = vt.GetProperty("IsValid");
            if (isValidProp != null && isValidProp.PropertyType == typeof(bool) && !(bool)(isValidProp.GetValue(ctRef) ?? false))
                return (rowId, "");

            var ctRow = vt.GetProperty("Value")?.GetValue(ctRef);
            var ctName = ctRow != null ? ExtractText(ctRow.GetType().GetProperty("Name")?.GetValue(ctRow)) : "";
            return (rowId, ctName);
        }
        catch
        {
            return (0, "");
        }
    }

    private static bool ReadBoolMember(object? obj, string name)
    {
        if (obj == null) return false;
        var p = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (p?.GetValue(obj) is bool b) return b;
        return false;
    }

    private static string ReadRefNameProperty(object obj, params string[] names)
    {
        var row = ReadRefRowObject(obj, names);
        if (row != null)
        {
            var nameProp = row.GetType().GetProperty("Name");
            if (nameProp != null)
                return ExtractText(nameProp.GetValue(row));
        }

        var prop = FindProp(obj.GetType(), names);
        return prop == null ? "" : ExtractText(prop.GetValue(obj));
    }

    private static ulong ReadUInt64Property(object obj, params string[] names)
    {
        var prop = FindProp(obj.GetType(), names);
        if (prop == null) return 0;
        return ToUInt64(prop.GetValue(obj));
    }

    private static List<string> ReadJobHints(object listing)
    {
        var jobs = new List<string>();
        var prop = FindProp(listing.GetType(), "JobsPresent", "Jobs");
        if (prop == null) return jobs;

        if (prop.GetValue(listing) is IEnumerable seq)
        {
            foreach (var item in seq)
            {
                if (item == null) continue;
                var rowIdProp = item.GetType().GetProperty("RowId");
                if (rowIdProp != null)
                {
                    var id = (uint)ToUInt64(rowIdProp.GetValue(item));
                    var label = JobMap.FromClassJobId(id);
                    if (!string.IsNullOrEmpty(label)) jobs.Add(label);
                }
            }
        }
        return jobs;
    }

    private static int ReadOccupiedSlotsCount(object listing, int jobHintCount, int otherCidCount)
    {
        var direct = (int)ReadUInt64Property(listing, "SlotsFilled", "CurrentPartySize", "PartySize");
        if (direct > 0) return direct;
        return Math.Max(jobHintCount, otherCidCount + 1);
    }

    private static PropertyInfo? FindProp(Type type, params string[] names)
    {
        foreach (var name in names)
        {
            var p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (p != null) return p;
        }
        return null;
    }

    private static string ExtractText(object? val)
    {
        if (val == null) return "";
        if (val is string s) return s;
        var textVal = val.GetType().GetProperty("TextValue");
        if (textVal?.GetValue(val) is string tv) return tv;
        return val.ToString() ?? "";
    }

    private static ulong ToUInt64(object? val) => val switch
    {
        null => 0,
        ulong ul => ul,
        long l => l > 0 ? (ulong)l : 0,
        uint ui => ui,
        int i => i > 0 ? (ulong)i : 0,
        ushort us => us,
        byte b => b,
        _ => 0,
    };

    public void Dispose()
    {
        _disposed = true;
        Plugin.Framework.Update -= OnFrameworkUpdate;
        Plugin.AddonLifecycle.UnregisterListener(OnDetailAddonEvent);
    }
}
