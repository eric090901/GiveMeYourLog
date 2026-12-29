using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace GiveMeYourLog;

public sealed class Plugin : IDalamudPlugin
{
    private const string MainCmd = "/myrank";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IPartyList PartyList { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IPartyFinderGui PartyFinderGui { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    internal static Configuration Configuration { get; private set; } = null!;

    private readonly WindowSystem _windowSystem = new("GiveMeYourLog");
    private readonly LocalCidCache _cidCache;
    private readonly CharaCardResolver _cardResolver;
    private readonly PartyFinderService _pfService;
    private readonly XivtcRankingClient _ranking;
    private readonly MainWindow _mainWindow;
    private readonly ConfigWindow _configWindow;
    private readonly PartyProfilesWindow _profilesWindow;

    public Plugin()
    {
        _instance = this;
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.Version < 2)
        {
            if (string.IsNullOrWhiteSpace(Configuration.ProfileUrlTemplate))
                Configuration.ProfileUrlTemplate = Configuration.DefaultProfileUrlTemplate;
            if (string.IsNullOrWhiteSpace(Configuration.DataBaseUrl))
                Configuration.DataBaseUrl = Configuration.DefaultDataBaseUrl;
            Configuration.Version = 2;
        }
        if (Configuration.Version < 3)
        {
            Configuration.EnableManualCardResolve = true;
            Configuration.AutoCloseResolvedCard = true;
            Configuration.PassiveCaptureCharaCard = true;
            if (Configuration.CharaCardCooldownMs < 800)
                Configuration.CharaCardCooldownMs = 1500;
            Configuration.Version = 3;
        }
        if (Configuration.Version < 4)
        {
            Configuration.PfRankMode = PfRankDisplayMode.DutyBest;
            Configuration.Version = 4;
        }
        if (!Enum.IsDefined(Configuration.PfRankMode))
            Configuration.PfRankMode = PfRankDisplayMode.DutyBest;
        // 去重舊設定檔中因反序列化重複附加的 Sources 項目
        if (Configuration.Sources.Count > 0)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deduped = new List<EncounterSource>();
            foreach (var s in Configuration.Sources)
            {
                var sig = $"{s.Key?.Trim()}|{s.JsonUrlOrPath?.Trim()}";
                if (seen.Add(sig))
                    deduped.Add(s);
            }
            Configuration.Sources = deduped;
        }
        Configuration.Save();

        _cidCache = new LocalCidCache();
        _cardResolver = new CharaCardResolver(_cidCache);
        _pfService = new PartyFinderService(_cidCache);
        _ranking = new XivtcRankingClient();

        _profilesWindow = new PartyProfilesWindow(
            _ranking,
            _pfService,
            _cidCache,
            _cardResolver,
            (name, world, focusKey, focusLabel) => _mainWindow!.OpenManualSearch(name, world, focusKey, focusLabel));

        _mainWindow = new MainWindow(
            _ranking,
            _pfService,
            _cidCache,
            _cardResolver,
            ToggleConfigUi,
            listingKey => _profilesWindow.OpenForPfListing(listingKey),
            () => _profilesWindow.OpenForCurrentParty());

        _configWindow = new ConfigWindow(_ranking, _pfService, _cidCache, _cardResolver);

        _windowSystem.AddWindow(_mainWindow);
        _windowSystem.AddWindow(_configWindow);
        _windowSystem.AddWindow(_profilesWindow);

        PartyFinderGui.ReceiveListing += _pfService.OnReceiveListing;

        CommandManager.AddHandler(MainCmd, new CommandInfo(OnCommand)
        {
            HelpMessage = "/myrank 開啟主視窗；/myrank config 設定；/myrank refresh 更新資料；/myrank pfdetail 讀取目前檢視招募；/myrank pfdiag 輸出 PF 結構；/myrank ccdiag 輸出 CharaCard 結構；/myrank resolve <CID> 測試解析。",
        });

        PluginInterface.UiBuilder.Draw += DrawUi;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

        if (!string.IsNullOrWhiteSpace(Configuration.DataBaseUrl) ||
            Configuration.Sources.Any(s => !string.IsNullOrWhiteSpace(s.JsonUrlOrPath)))
        {
            _ = _ranking.RefreshAsync(force: false);
        }
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();
        var lower = trimmed.ToLowerInvariant();

        if (lower.StartsWith("resolve ", StringComparison.Ordinal))
        {
            var cidStr = trimmed["resolve ".Length..].Trim();
            if (ulong.TryParse(cidStr, out var cid) && cid >= PartyFinderService.MinValidContentId)
                _cardResolver.EnqueueListing("manual_cmd", [cid]);
            else
                Log.Warning($"[GiveMeYourLog] 無效的 CID：{cidStr}");
            return;
        }

        switch (lower)
        {
            case "config":
            case "設定":
                ToggleConfigUi();
                break;
            case "refresh":
            case "更新":
                _ = _ranking.RefreshAsync(force: true);
                break;
            case "pfdetail":
                _pfService.ReadLastViewedListing(forceLog: true);
                break;
            case "pfdiag":
                _pfService.DumpDiagnosticsToLog();
                _cardResolver.DumpDiagnosticsToLog();
                break;
            case "ccdiag":
                _cardResolver.DumpDiagnosticsToLog();
                break;
            default:
                ToggleMainUi();
                break;
        }
    }

    internal static IReadOnlyList<EncounterMeta> LoadedEncountersForDiag()
        => _instance?._ranking.LoadedEncounters ?? [];

    private static Plugin? _instance;

    private void ToggleMainUi() => _mainWindow.Toggle();
    private void ToggleConfigUi() => _configWindow.Toggle();
    private void DrawUi() => _windowSystem.Draw();

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= DrawUi;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        PartyFinderGui.ReceiveListing -= _pfService.OnReceiveListing;
        CommandManager.RemoveHandler(MainCmd);
        _windowSystem.RemoveAllWindows();
        _pfService.Dispose();
        _cardResolver.Dispose();
        _cidCache.Flush(force: true);
        _ranking.Dispose();
        if (_instance == this) _instance = null;
    }
}
