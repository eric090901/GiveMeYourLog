using System.Collections.Concurrent;
using System.Reflection;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace GiveMeYourLog;

/// <summary>
/// B 方法：僅在使用者手動點擊「解析成員」（或手動測試指令）時，
/// 依序透過遊戲內建 AgentCharaCard 查詢該團未知 ContentId 並存入本機 cid_cache.json。
/// 同時支援被動監聽使用者自行開啟的冒險者銘牌，零額外請求累積快取。
/// </summary>
public sealed class CharaCardResolver : IDisposable
{
    private const string AddonName = "CharaCard";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private sealed class ResolveRequest
    {
        public required ulong ContentId { get; init; }
        public required string ListingKey { get; init; }
        public DateTime SentUtc { get; set; }
    }

    private readonly LocalCidCache _cidCache;
    private readonly Queue<ResolveRequest> _queue = new();
    private readonly HashSet<ulong> _queuedIds = new();
    private readonly ConcurrentDictionary<string, string> _listingStatus = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    private ResolveRequest? _active;
    private DateTime _nextSendUtc = DateTime.MinValue;
    private bool _pendingClose;
    private DateTime _closeAfterUtc = DateTime.MinValue;
    private bool _disposed;

    public string GlobalStatus { get; private set; } = "待命中（手動點擊「解析成員」才會觸發）";
    public bool IsBusy
    {
        get
        {
            lock (_lock) return _active != null || _queue.Count > 0;
        }
    }

    public int QueuedCount
    {
        get
        {
            lock (_lock) return _queue.Count + (_active != null ? 1 : 0);
        }
    }

    public CharaCardResolver(LocalCidCache cidCache)
    {
        _cidCache = cidCache;
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, AddonName, OnCharaCardEvent);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, AddonName, OnCharaCardEvent);
        Plugin.Framework.Update += OnFrameworkUpdate;
    }

    public string GetListingStatus(string listingKey)
        => _listingStatus.TryGetValue(listingKey, out var s) ? s : "";

    /// <summary>
    /// 將單一招募中尚未存在於本機快取的 ContentId 加入排隊。
    /// </summary>
    public int EnqueueListing(string listingKey, IEnumerable<ulong> contentIds)
    {
        if (!Plugin.Configuration.EnableManualCardResolve)
        {
            _listingStatus[listingKey] = "已停用（請至設定勾選啟用）";
            GlobalStatus = "目前已停用手動名片解析（請至設定開啟）";
            return 0;
        }

        var added = 0;
        lock (_lock)
        {
            foreach (var cid in contentIds)
            {
                if (cid < PartyFinderService.MinValidContentId || _cidCache.Contains(cid))
                    continue;
                if (_active?.ContentId == cid || _queuedIds.Contains(cid))
                    continue;

                _queue.Enqueue(new ResolveRequest { ContentId = cid, ListingKey = listingKey });
                _queuedIds.Add(cid);
                added++;
            }
        }

        if (added > 0)
        {
            _listingStatus[listingKey] = $"排隊中（{added} 人）";
            GlobalStatus = $"已加入 {added} 位成員待解析（共 {QueuedCount} 筆）";
        }
        else
        {
            _listingStatus[listingKey] = "無新增可解析 CID";
        }
        return added;
    }

    public void CancelAll()
    {
        lock (_lock)
        {
            _queue.Clear();
            _queuedIds.Clear();
            if (_active != null)
            {
                _listingStatus[_active.ListingKey] = "已取消";
                _active = null;
            }
        }
        GlobalStatus = "已取消解析佇列";
    }

    private unsafe void OnFrameworkUpdate(IFramework framework)
    {
        if (_disposed) return;

        // 1. 若剛解析完成且設定自動關閉，於下個 Framework tick 安全關閉視窗避免重入異常
        if (_pendingClose && DateTime.UtcNow >= _closeAfterUtc)
        {
            _pendingClose = false;
            TryCloseCharaCardAddon();
            return;
        }

        var now = DateTime.UtcNow;

        // 2. 檢查目前進行中的請求是否逾時
        ResolveRequest? activeCopy;
        lock (_lock)
        {
            activeCopy = _active;
            if (activeCopy != null && now - activeCopy.SentUtc > RequestTimeout)
            {
                if (TryCaptureCurrentCardData(activeCopy.ContentId))
                {
                    _listingStatus[activeCopy.ListingKey] = "已解析";
                    GlobalStatus = $"已完成 CID {activeCopy.ContentId}";
                }
                else
                {
                    _listingStatus[activeCopy.ListingKey] = "解析逾時（無回應或對方設為私密）";
                    GlobalStatus = $"CID {activeCopy.ContentId} 逾時，略過";
                }
                _active = null;
                activeCopy = null;
                ScheduleCooldown();
            }
        }

        if (activeCopy != null || now < _nextSendUtc || _pendingClose)
            return;

        // 3. 從佇列取出下一筆執行（單筆序列化，嚴格遵守冷卻間隔）
        ResolveRequest? next = null;
        lock (_lock)
        {
            while (_queue.Count > 0)
            {
                var candidate = _queue.Dequeue();
                _queuedIds.Remove(candidate.ContentId);

                if (_cidCache.Contains(candidate.ContentId))
                    continue;

                next = candidate;
                next.SentUtc = now;
                _active = next;
                break;
            }
        }

        if (next == null)
        {
            _cidCache.Flush();
            return;
        }

        try
        {
            var agent = AgentCharaCard.Instance();
            if (agent == null)
            {
                FailActive("找不到 AgentCharaCard");
                return;
            }

            _listingStatus[next.ListingKey] = $"解析中（CID尾碼: {next.ContentId % 100000}）...";
            GlobalStatus = $"正在查詢 CID {next.ContentId}（剩餘佇列：{_queue.Count}）";
            agent->OpenCharaCard(next.ContentId);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, $"[GiveMeYourLog][CharaCard] 呼叫 OpenCharaCard 失敗：CID={next.ContentId}");
            FailActive($"呼叫失敗：{ex.Message}");
        }
    }

    private void OnCharaCardEvent(AddonEvent type, AddonArgs args)
    {
        try
        {
            ResolveRequest? activeCopy;
            lock (_lock) activeCopy = _active;

            if (activeCopy != null)
            {
                if (TryCaptureCurrentCardData(activeCopy.ContentId))
                {
                    lock (_lock)
                    {
                        _active = null;
                        ScheduleCooldown();
                    }

                    var remaining = QueuedCount;
                    _listingStatus[activeCopy.ListingKey] = remaining > 0 ? $"已更新（尚餘 {remaining}）" : "解析完成";
                    GlobalStatus = remaining > 0 ? $"已寫入本機快取，等待冷卻（剩 {remaining} 筆）" : "解析完成，已存入本機快取";
                    _cidCache.Flush(force: remaining == 0);

                    if (Plugin.Configuration.AutoCloseResolvedCard)
                    {
                        _pendingClose = true;
                        _closeAfterUtc = DateTime.UtcNow.AddMilliseconds(60);
                    }
                }
            }
            else if (Plugin.Configuration.PassiveCaptureCharaCard)
            {
                // 使用者自己手動開啟他人名片時，順便記錄到本機快取（零額外請求）
                if (TryCaptureCurrentCardData(expectedCid: null))
                    _cidCache.Flush();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "[GiveMeYourLog][CharaCard] 處理 CharaCard 事件失敗");
        }
    }

    private void FailActive(string reason)
    {
        lock (_lock)
        {
            if (_active != null)
            {
                _listingStatus[_active.ListingKey] = reason;
                _active = null;
            }
            ScheduleCooldown();
        }
        GlobalStatus = reason;
    }

    private void ScheduleCooldown()
    {
        var ms = Math.Clamp(Plugin.Configuration.CharaCardCooldownMs, 800, 10000);
        _nextSendUtc = DateTime.UtcNow.AddMilliseconds(ms);
    }

    private unsafe bool TryCaptureCurrentCardData(ulong? expectedCid)
    {
        var agent = AgentCharaCard.Instance();
        if (agent == null) return false;

        var data = agent->Data;
        if (data == null) return false;

        var cid = data->ContentId;
        if (cid == 0) return false;
        if (expectedCid.HasValue && cid != expectedCid.Value) return false;

        var name = data->Name.ToString().Trim('\0', ' ');
        if (string.IsNullOrWhiteSpace(name)) return false;

        var worldId = data->WorldId;
        var worldName = ResolveWorldName(worldId);

        _cidCache.Record(cid, name, worldName);
        Plugin.Log.Information(
            $"[GiveMeYourLog][CharaCard] 已記錄：CID={cid} -> {name} ({worldName}), IsNotCreated={data->IsNotCreated}");
        return true;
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

    private unsafe void TryCloseCharaCardAddon()
    {
        try
        {
            var agent = AgentCharaCard.Instance();
            if (agent != null)
            {
                agent->Hide();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "[GiveMeYourLog][CharaCard] 隱藏 CharaCard 視窗失敗");
        }
    }

    public void DumpDiagnosticsToLog()
    {
        var agentType = typeof(AgentCharaCard);
        var methods = agentType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))}):{m.ReturnType.Name}");
        var fields = agentType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(f => $"{f.Name}:{f.FieldType.Name}");

        Plugin.Log.Information($"[GiveMeYourLog][CCDiag] AgentCharaCard 方法={string.Join(", ", methods)}");
        Plugin.Log.Information($"[GiveMeYourLog][CCDiag] AgentCharaCard 欄位={string.Join(", ", fields)}");

        var dataField = agentType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .FirstOrDefault(f => f.FieldType.IsPointer &&
                (f.Name.Contains("Data", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("Storage", StringComparison.OrdinalIgnoreCase)));
        var elemType = dataField?.FieldType.GetElementType();
        if (elemType != null)
        {
            var subFields = elemType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Select(f => $"{f.Name}:{f.FieldType.Name}");
            Plugin.Log.Information($"[GiveMeYourLog][CCDiag] {elemType.Name} 欄位={string.Join(", ", subFields)}");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Plugin.Framework.Update -= OnFrameworkUpdate;
        Plugin.AddonLifecycle.UnregisterListener(OnCharaCardEvent);
        CancelAll();
    }
}
