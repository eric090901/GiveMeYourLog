using System.IO;
using System.Text.Json;

namespace GiveMeYourLog;

/// <summary>
/// 純本機 ContentId -> (角色名稱, 伺服器) 快取。
/// 只保存在本機磁碟，不會上傳到任何外部伺服器。
/// </summary>
public sealed class LocalCidCache
{
    private readonly string _filePath;
    private readonly object _lock = new();
    private Dictionary<string, CachedPlayer> _map = new(StringComparer.Ordinal);
    private bool _dirty;
    private DateTime _lastSavedUtc = DateTime.UtcNow;

    public LocalCidCache()
    {
        _filePath = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "cid_cache.json");
        Load();
    }

    public int Count
    {
        get { lock (_lock) return _map.Count; }
    }

    public bool Contains(ulong cid)
    {
        if (cid == 0) return false;
        lock (_lock) return _map.ContainsKey(cid.ToString());
    }

    public void Record(ulong cid, string name, string world)
    {
        if (cid == 0 || string.IsNullOrWhiteSpace(name)) return;
        var key = cid.ToString();
        var cleanName = name.Trim();
        var cleanWorld = world.Trim();

        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing) &&
                existing.Name == cleanName &&
                (string.IsNullOrEmpty(cleanWorld) || existing.World == cleanWorld))
                return;

            _map[key] = new CachedPlayer
            {
                Name = cleanName,
                World = string.IsNullOrEmpty(cleanWorld) && existing != null ? existing.World : cleanWorld,
                LastSeenIso = DateTime.UtcNow.ToString("O"),
            };
            _dirty = true;
        }
    }

    public bool TryGet(ulong cid, out CachedPlayer player)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(cid.ToString(), out var found))
            {
                player = found;
                return true;
            }
        }
        player = new CachedPlayer();
        return false;
    }

    public void Clear()
    {
        lock (_lock)
        {
            _map.Clear();
            _dirty = true;
        }
        Flush(force: true);
    }

    public void Flush(bool force = false)
    {
        string json;
        lock (_lock)
        {
            if (!_dirty) return;
            if (!force && DateTime.UtcNow - _lastSavedUtc < TimeSpan.FromSeconds(15)) return;

            json = JsonSerializer.Serialize(_map);
            _dirty = false;
            _lastSavedUtc = DateTime.UtcNow;
        }

        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(_filePath, json);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[GiveMeYourLog] 儲存本機 CID 快取失敗");
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, CachedPlayer>>(json);
            if (loaded != null)
            {
                lock (_lock) _map = loaded;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "[GiveMeYourLog] 讀取本機 CID 快取失敗");
        }
    }
}
