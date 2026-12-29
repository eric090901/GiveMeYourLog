using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace GiveMeYourLog;

public sealed class XivtcRankingClient : IDisposable
{
    private static readonly TimeSpan MinRefreshInterval = TimeSpan.FromSeconds(30);
    private const int MaxConcurrentDownloads = 2;

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _sem = new(1, 1);
    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, string> _etags = new();

    private volatile Dictionary<string, List<RankingEntry>> _index = [];
    private volatile List<EncounterMeta> _encounters = [];
    private readonly ConcurrentDictionary<string, EncounterMeta?> _dutyMatchCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _loggedUnmatchedHighEnd = new(StringComparer.Ordinal);

    private volatile string _status = "尚未載入排行資料（點「更新排行資料」開始下載）";
    private volatile bool _loading;
    private DateTime _lastAttempt = DateTime.MinValue;

    public bool IsLoading => _loading;
    public string Status => _status;
    public int TotalPlayers => _index.Count;
    public int TotalEntries => _index.Values.Sum(v => v.Count);
    public IReadOnlyList<EncounterMeta> LoadedEncounters => _encounters;

    public XivtcRankingClient()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Add("User-Agent", "GiveMeYourLog/0.2.9 (Local Plugin)");
        _cacheDir = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "cache");
    }

    public async Task RefreshAsync(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (now - _lastAttempt < MinRefreshInterval) return;
        if (!await _sem.WaitAsync(0)) return;

        _lastAttempt = now;
        _loading = true;

        try
        {
            var cfg = Plugin.Configuration;
            var cacheMaxAge = TimeSpan.FromMinutes(Math.Clamp(cfg.CacheMinutes, 10, 1440));
            Directory.CreateDirectory(_cacheDir);

            var allEntries = new List<RankingEntry>();
            var encounterMetas = new Dictionary<string, EncounterMeta>(StringComparer.OrdinalIgnoreCase);
            var loadedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var okSources = 0;
            DateTimeOffset? latestDataTime = null;

            // 模式 A：DataBaseUrl 對應 /data/rankings/{key}.json
            if (!string.IsNullOrWhiteSpace(cfg.DataBaseUrl))
            {
                var baseUrl = cfg.DataBaseUrl.Trim().TrimEnd('/');
                _status = "讀取 encounters.json...";
                var encJson = await LoadResourceAsync("encounters", $"{baseUrl}/encounters.json", force, cacheMaxAge);
                List<EncounterMeta> encList = !string.IsNullOrWhiteSpace(encJson)
                    ? ParseEncounterList(encJson)
                    : [];

                // 若 encounters.json 未找到或格式不同，自動退回 Sources 內設定的副本 key
                if (encList.Count == 0)
                {
                    encList = cfg.Sources
                        .Where(s => !string.IsNullOrWhiteSpace(s.Key) && string.IsNullOrWhiteSpace(s.JsonUrlOrPath))
                        .Select(s => new EncounterMeta
                        {
                            Key = s.Key.Trim(),
                            RawName = s.Label.Trim(),
                            Label = EncounterMap.DisplayLabel(s.Key, s.Label),
                            Category = EncounterMap.NormalizeCategory(s.Key, s.Category),
                        })
                        .ToList();

                    if (encList.Count > 0)
                        Plugin.Log.Information($"[GiveMeYourLog] 未讀到 encounters.json，改依 Sources 清單下載 {encList.Count} 個副本。");
                }

                if (encList.Count > 0)
                {
                    _status = $"下載 {encList.Count} 個副本排名...";
                    using var throttle = new SemaphoreSlim(MaxConcurrentDownloads, MaxConcurrentDownloads);

                    var tasks = encList.Select(async enc =>
                    {
                        await throttle.WaitAsync();
                        try
                        {
                            var rJson = await LoadResourceAsync(
                                $"rank_{enc.Key}",
                                $"{baseUrl}/rankings/{enc.Key}.json",
                                force,
                                cacheMaxAge);

                            if (string.IsNullOrWhiteSpace(rJson))
                                return (Key: enc.Key, Meta: (EncounterMeta?)null, Entries: new List<RankingEntry>(), Updated: (DateTimeOffset?)null);

                            var parsed = ParseRankingFile(rJson, enc.Key, enc.Label, enc.Category, enc);
                            ComputeRanksAndPr(parsed.Entries);
                            return (Key: enc.Key, Meta: (EncounterMeta?)parsed.Meta, Entries: parsed.Entries, Updated: parsed.UpdatedAt);
                        }
                        finally
                        {
                            throttle.Release();
                        }
                    });

                    var results = await Task.WhenAll(tasks);
                    foreach (var r in results)
                    {
                        if (r.Entries.Count == 0) continue;
                        allEntries.AddRange(r.Entries);
                        loadedKeys.Add(r.Key);
                        if (r.Meta != null)
                            encounterMetas[r.Key] = r.Meta;
                        okSources++;
                        if (r.Updated.HasValue && (latestDataTime is null || r.Updated.Value > latestDataTime.Value))
                            latestDataTime = r.Updated;
                    }
                }
            }

            // 模式 B：個別指定 URL 或本機 .json 檔（跳過模式 A 已成功下載的 key，避免重複）
            var customSources = cfg.Sources
                .Where(s => !string.IsNullOrWhiteSpace(s.JsonUrlOrPath) && !loadedKeys.Contains(s.Key))
                .ToList();

            foreach (var src in customSources)
            {
                _status = $"讀取中：{src.Label}...";
                var json = await LoadResourceAsync(src.Key, src.JsonUrlOrPath.Trim(), force, cacheMaxAge);
                if (string.IsNullOrWhiteSpace(json)) continue;

                var parsed = ParseRankingFile(json, src.Key, src.Label, src.Category, null);
                if (parsed.Entries.Count == 0) continue;

                ComputeRanksAndPr(parsed.Entries);
                allEntries.AddRange(parsed.Entries);
                loadedKeys.Add(src.Key);
                encounterMetas[src.Key] = parsed.Meta;
                okSources++;
                if (parsed.UpdatedAt.HasValue && (latestDataTime is null || parsed.UpdatedAt.Value > latestDataTime.Value))
                    latestDataTime = parsed.UpdatedAt;
            }

            if (string.IsNullOrWhiteSpace(cfg.DataBaseUrl) && customSources.Count == 0)
            {
                _status = "尚未設定 JSON 來源（請開 /myrank config 填入網址或本機測試檔）";
                return;
            }

            _index = BuildIndex(allEntries);
            _encounters = encounterMetas.Values.ToList();
            _dutyMatchCache.Clear();
            _loggedUnmatchedHighEnd.Clear();
            var dataTimeText = latestDataTime.HasValue
                ? $"資料更新：{latestDataTime.Value.ToLocalTime():yyyy-MM-dd HH:mm}"
                : $"載入時間：{DateTime.Now:yyyy-MM-dd HH:mm}";

            _status = okSources > 0
                ? $"已載入 {okSources} 個副本，{TotalPlayers} 位玩家 / {TotalEntries} 筆紀錄（{dataTimeText}）"
                : "未解析到任何紀錄，請開 /xllog 檢視 [GiveMeYourLog] 訊息";
        }
        catch (Exception ex)
        {
            _status = $"載入失敗：{ex.Message}";
            Plugin.Log.Error(ex, "[GiveMeYourLog] 載入排行失敗");
        }
        finally
        {
            _loading = false;
            _sem.Release();
        }
    }

    private async Task<string?> LoadResourceAsync(string cacheKey, string location, bool force, TimeSpan maxAge)
    {
        var isRemote = location.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || location.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        if (!isRemote)
        {
            if (!File.Exists(location))
            {
                Plugin.Log.Warning($"[GiveMeYourLog] 找不到本機檔：{location}");
                return null;
            }
            return await File.ReadAllTextAsync(location);
        }

        var cacheFile = Path.Combine(_cacheDir, $"{SanitizeFileName(cacheKey)}.json");
        if (!force && File.Exists(cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < maxAge)
            return await File.ReadAllTextAsync(cacheFile);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, location);
            if (_etags.TryGetValue(location, out var etag))
                req.Headers.TryAddWithoutValidation("If-None-Match", etag);

            using var resp = await _http.SendAsync(req);
            if (resp.StatusCode == HttpStatusCode.NotModified && File.Exists(cacheFile))
                return await File.ReadAllTextAsync(cacheFile);

            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync();

            var newEtag = resp.Headers.ETag?.Tag;
            if (!string.IsNullOrEmpty(newEtag))
                _etags[location] = newEtag;

            await File.WriteAllTextAsync(cacheFile, body);
            return body;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, $"[GiveMeYourLog] 下載失敗：{location}");
            if (File.Exists(cacheFile)) return await File.ReadAllTextAsync(cacheFile);
            return null;
        }
    }

    private static List<EncounterMeta> ParseEncounterList(string json)
    {
        var list = new List<EncounterMeta>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement arr;

            if (root.ValueKind == JsonValueKind.Array)
                arr = root;
            else if (root.ValueKind == JsonValueKind.Object && TryGetArray(root, out arr, "encounters", "data", "items"))
                { }
            else
                return list;

            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var key = TryGetString(item, "key", "id") ?? "";
                if (string.IsNullOrWhiteSpace(key)) continue;
                var name = TryGetString(item, "name", "label") ?? key;
                var cat = TryGetString(item, "category") ?? "";
                var cfcRaw = TryGetInt(item, "content_finder_condition_id", "contentFinderConditionId", "cfc_id", "duty_id");
                list.Add(new EncounterMeta
                {
                    Key = key.Trim(),
                    RawName = name.Trim(),
                    Label = EncounterMap.DisplayLabel(key, name),
                    Category = EncounterMap.NormalizeCategory(key, cat),
                    ZoneId = TryGetInt(item, "zone_id", "zoneId"),
                    EncounterId = TryGetInt(item, "encounter_id", "encounterId"),
                    Difficulty = TryGetInt(item, "difficulty"),
                    ContentFinderConditionId = cfcRaw.HasValue && cfcRaw.Value > 0 ? (uint)cfcRaw.Value : null,
                });
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[GiveMeYourLog] 解析 encounters.json 失敗");
        }
        return list;
    }

    private static (List<RankingEntry> Entries, DateTimeOffset? UpdatedAt, EncounterMeta Meta) ParseRankingFile(
        string json,
        string encKey,
        string encLabel,
        string category,
        EncounterMeta? baseMeta)
    {
        var list = new List<RankingEntry>();
        DateTimeOffset? updatedAt = null;
        var rawName = baseMeta?.RawName ?? encLabel;
        var effectiveLabel = encLabel;
        var effectiveCategory = category;
        var zoneId = baseMeta?.ZoneId;
        var encounterId = baseMeta?.EncounterId;
        var difficulty = baseMeta?.Difficulty;
        var cfcId = baseMeta?.ContentFinderConditionId;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement arr;

            if (root.ValueKind == JsonValueKind.Object)
            {
                var updatedIso = TryGetString(root, "updated_at_iso", "updatedAt");
                if (!string.IsNullOrWhiteSpace(updatedIso) &&
                    DateTimeOffset.TryParse(updatedIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDt))
                {
                    updatedAt = parsedDt;
                }

                if (TryGetProp(root, out var encObj, "encounter") && encObj.ValueKind == JsonValueKind.Object)
                {
                    var fileName = TryGetString(encObj, "name");
                    var fileCat = TryGetString(encObj, "category");
                    if (!string.IsNullOrWhiteSpace(fileName))
                        rawName = fileName.Trim();
                    if (string.IsNullOrWhiteSpace(effectiveLabel) || effectiveLabel == encKey)
                        effectiveLabel = EncounterMap.DisplayLabel(encKey, rawName);
                    if (string.IsNullOrWhiteSpace(effectiveCategory) && !string.IsNullOrWhiteSpace(fileCat))
                        effectiveCategory = EncounterMap.NormalizeCategory(encKey, fileCat);

                    zoneId ??= TryGetInt(encObj, "zone_id", "zoneId");
                    encounterId ??= TryGetInt(encObj, "encounter_id", "encounterId");
                    difficulty ??= TryGetInt(encObj, "difficulty");
                    var fileCfc = TryGetInt(encObj, "content_finder_condition_id", "contentFinderConditionId", "cfc_id", "duty_id");
                    if (cfcId is null && fileCfc.HasValue && fileCfc.Value > 0)
                        cfcId = (uint)fileCfc.Value;
                }
            }

            if (root.ValueKind == JsonValueKind.Array)
            {
                arr = root;
            }
            else if (root.ValueKind == JsonValueKind.Object &&
                     TryGetArray(root, out arr, "ranking_entries", "entries", "rankings", "data", "rows", "items"))
            { }
            else
            {
                var keys = root.ValueKind == JsonValueKind.Object
                    ? string.Join(", ", root.EnumerateObject().Select(p => p.Name))
                    : root.ValueKind.ToString();
                Plugin.Log.Warning($"[GiveMeYourLog] {encKey} 找不到陣列，頂層欄位：{keys}");
                return (list, updatedAt, new EncounterMeta
                {
                    Key = encKey,
                    RawName = rawName,
                    Label = effectiveLabel,
                    Category = effectiveCategory,
                    ZoneId = zoneId,
                    EncounterId = encounterId,
                    Difficulty = difficulty,
                    ContentFinderConditionId = cfcId,
                });
            }

            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = TryGetString(item, "character_name", "characterName", "player_name", "playerName", "name", "player");
                if (string.IsNullOrWhiteSpace(name)) continue;

                var server = TryGetString(item, "server", "world", "home_world", "homeWorld") ?? "";
                var jobRaw = TryGetString(item, "job", "job_name", "jobName", "class_job") ?? "";
                var rdps = TryGetDouble(item, "rdps", "rDPS", "r_dps") ?? 0;

                list.Add(new RankingEntry
                {
                    EncounterKey = encKey,
                    EncounterLabel = effectiveLabel,
                    Category = effectiveCategory,
                    PlayerName = name.Trim(),
                    Server = server.Trim(),
                    Job = JobMap.Normalize(jobRaw),
                    Rank = TryGetInt(item, "rank", "job_rank", "jobRank") ?? 0,
                    Pr = TryGetInt(item, "pr", "PR", "percentile"),
                    Rdps = rdps,
                    Adps = TryGetDouble(item, "adps", "aDPS", "a_dps"),
                    Dps = TryGetDouble(item, "dps", "DPS"),
                    GcdUptime = TryGetDouble(item, "gcd_uptime", "gcdUptime", "uptime"),
                    ActivePercent = TryGetDouble(item, "active_percent", "activePercent"),
                    ClearTimeSeconds = TryGetDouble(item, "clear_time_seconds", "combat_time_seconds"),
                    GcdLengthMs = TryGetInt(item, "gcd_length_ms", "gcdLengthMs"),
                    CritPct = TryGetDouble(item, "crit_pct"),
                    DhPct = TryGetDouble(item, "dh_pct"),
                    PosPct = TryGetDouble(item, "pos_pct"),
                    Potions = TryGetInt(item, "potions"),
                    Deaths = TryGetInt(item, "deaths", "death_count"),
                    ReportCode = TryGetString(item, "report_code"),
                    FightId = TryGetInt(item, "fight_id"),
                    NameWas = TryGetString(item, "name_was"),
                    ServerWas = TryGetString(item, "server_was"),
                });
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, $"[GiveMeYourLog] 解析 {encKey} JSON 失敗");
        }

        return (list, updatedAt, new EncounterMeta
        {
            Key = encKey,
            RawName = rawName,
            Label = effectiveLabel,
            Category = effectiveCategory,
            ZoneId = zoneId,
            EncounterId = encounterId,
            Difficulty = difficulty,
            ContentFinderConditionId = cfcId,
        });
    }

    private static void ComputeRanksAndPr(List<RankingEntry> entries)
    {
        foreach (var jobGroup in entries.GroupBy(e => e.Job, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = jobGroup.OrderByDescending(e => e.Rdps).ToList();
            var sample = ordered.Count;
            var maxRdps = sample > 0 ? ordered[0].Rdps : 0;

            for (var i = 0; i < sample; i++)
            {
                var e = ordered[i];
                e.SampleSize = sample;
                if (e.Rank <= 0) e.Rank = i + 1;
                if (e.Pr is null && sample >= 20)
                    e.Pr = (int)Math.Round((sample - e.Rank) / (double)(sample - 1) * 100);
                if (e.RdpsPct is null && maxRdps > 0)
                    e.RdpsPct = e.Rdps / maxRdps * 100.0;
            }
        }
    }

    private static Dictionary<string, List<RankingEntry>> BuildIndex(List<RankingEntry> entries)
    {
        var idx = new Dictionary<string, List<RankingEntry>>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            var key = e.PlayerName.ToLowerInvariant();
            if (!idx.TryGetValue(key, out var list))
                idx[key] = list = [];
            list.Add(e);
        }
        return idx;
    }

    public List<RankingEntry> Query(string playerName, string? world, string categoryTab)
    {
        var key = playerName.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(key) || !_index.TryGetValue(key, out var list)) return [];

        IEnumerable<RankingEntry> q = list;
        if (Plugin.Configuration.FilterByWorld && !string.IsNullOrWhiteSpace(world) &&
            list.Any(e => !string.IsNullOrEmpty(e.Server)))
        {
            q = q.Where(e => string.Equals(e.Server, world, StringComparison.OrdinalIgnoreCase));
        }
        if (categoryTab != "全部")
        {
            q = q.Where(e => string.Equals(e.Category, categoryTab, StringComparison.OrdinalIgnoreCase));
        }

        return q
            .OrderBy(e => e.IsProg ? 1 : 0)
            .ThenByDescending(e => e.Pr ?? -1)
            .ThenBy(e => e.Rank <= 0 ? int.MaxValue : e.Rank)
            .ToList();
    }

    public EncounterMeta? ResolveEncounterForPf(PfListingSnapshot snap)
    {
        if (string.IsNullOrWhiteSpace(snap.DutyName) && snap.DutyId == 0)
            return null;

        var encounters = _encounters;
        if (encounters.Count == 0)
            return null;

        var cacheKey = $"{snap.DutyId}|{snap.DutyName}";
        if (_dutyMatchCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var matched = EncounterMap.MatchEncounter(snap.DutyName, snap.DutyId, encounters);
        _dutyMatchCache[cacheKey] = matched;

        if (matched == null && (snap.IsHighEndDuty || snap.PfCategory == PfCategoryMap.HighEndDuty) &&
            !string.IsNullOrWhiteSpace(snap.DutyName) &&
            _loggedUnmatchedHighEnd.TryAdd(cacheKey, 0))
        {
            Plugin.Log.Information(
                $"[GiveMeYourLog][EncounterMatch] 高難度招募尚未匹配到排行副本：DutyName='{snap.DutyName}' (DutyId={snap.DutyId})，已載入 {encounters.Count} 個副本。");
        }

        return matched;
    }

    public PfMemberRankResult QueryForPfMember(
        string playerName,
        string? world,
        EncounterMeta? matchedEncounter,
        string? currentSlotJob,
        PfRankDisplayMode mode)
    {
        var allEntries = Query(playerName, world, "全部");
        var overallBest = allEntries.FirstOrDefault();
        var hasAny = allEntries.Count > 0;

        if (mode == PfRankDisplayMode.OverallBest)
        {
            return new PfMemberRankResult
            {
                MatchedEncounterKey = matchedEncounter?.Key ?? "",
                MatchedEncounterLabel = matchedEncounter?.Label ?? "",
                DisplayedEntry = overallBest,
                BestInEncounter = matchedEncounter != null
                    ? allEntries.FirstOrDefault(e => string.Equals(e.EncounterKey, matchedEncounter.Key, StringComparison.OrdinalIgnoreCase))
                    : null,
                OverallBest = overallBest,
                IsUnmatchedDutyFallback = matchedEncounter == null,
                HasAnyRecordAnywhere = hasAny,
            };
        }

        if (matchedEncounter == null)
        {
            return new PfMemberRankResult
            {
                DisplayedEntry = overallBest,
                OverallBest = overallBest,
                IsUnmatchedDutyFallback = true,
                HasAnyRecordAnywhere = hasAny,
            };
        }

        var inEnc = allEntries
            .Where(e => string.Equals(e.EncounterKey, matchedEncounter.Key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var bestInEnc = inEnc.FirstOrDefault();

        RankingEntry? sameJobInEnc = null;
        if (!string.IsNullOrWhiteSpace(currentSlotJob))
        {
            sameJobInEnc = inEnc.FirstOrDefault(e =>
                string.Equals(e.Job, currentSlotJob, StringComparison.OrdinalIgnoreCase));
        }

        RankingEntry? displayed;
        var isFallbackOther = false;
        var isAltJob = false;

        if (mode == PfRankDisplayMode.DutyPreferSameJob)
        {
            if (sameJobInEnc != null)
            {
                displayed = sameJobInEnc;
            }
            else if (bestInEnc != null)
            {
                displayed = bestInEnc;
                isAltJob = !string.IsNullOrWhiteSpace(currentSlotJob);
            }
            else
            {
                displayed = null;
            }
        }
        else if (mode == PfRankDisplayMode.DutyFallbackAll)
        {
            if (bestInEnc != null)
            {
                displayed = bestInEnc;
            }
            else
            {
                displayed = overallBest;
                isFallbackOther = overallBest != null;
            }
        }
        else
        {
            displayed = bestInEnc;
        }

        return new PfMemberRankResult
        {
            MatchedEncounterKey = matchedEncounter.Key,
            MatchedEncounterLabel = matchedEncounter.Label,
            DisplayedEntry = displayed,
            BestInEncounter = bestInEnc,
            SameJobInEncounter = sameJobInEnc,
            OverallBest = overallBest,
            AllInEncounter = inEnc,
            IsFallbackOtherDuty = isFallbackOther,
            IsAltJobInEncounter = isAltJob,
            HasAnyRecordAnywhere = hasAny,
        };
    }

    private static bool TryGetArray(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Array &&
                names.Any(n => string.Equals(prop.Name, n, StringComparison.OrdinalIgnoreCase)))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryGetProp(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (names.Any(n => string.Equals(prop.Name, n, StringComparison.OrdinalIgnoreCase)))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, params string[] names)
        => TryGetProp(obj, out var v, names) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? TryGetDouble(JsonElement obj, params string[] names)
    {
        if (!TryGetProp(obj, out var v, names)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    private static int? TryGetInt(JsonElement obj, params string[] names)
    {
        var d = TryGetDouble(obj, names);
        return d.HasValue ? (int)Math.Round(d.Value) : null;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "source" : cleaned;
    }

    public void Dispose()
    {
        _http.Dispose();
        _sem.Dispose();
    }
}
