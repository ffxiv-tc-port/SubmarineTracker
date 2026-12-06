using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.IoC;
using Dalamud.Plugin;
// API13 的 ISigScanner 在 Dalamud.Game；API15 把它移到 Dalamud.Plugin.Services，
// 所以上游拿掉了這行 using。合併時會被一併刪掉，這裡要留著。
using Dalamud.Game;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using SubmarineTracker.Attributes;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using SubmarineTracker.Data;
using SubmarineTracker.IPC;
using SubmarineTracker.Manager;
using SubmarineTracker.Resources;
using SubmarineTracker.Windows;
using SubmarineTracker.Windows.Main;
using SubmarineTracker.Windows.Loot;
using SubmarineTracker.Windows.Helpy;
using SubmarineTracker.Windows.Config;
using SubmarineTracker.Windows.Builder;
using SubmarineTracker.Windows.Overlays;

namespace SubmarineTracker;

public class Plugin : IDalamudPlugin
{
    [PluginService] public static IDataManager Data { get; private set; } = null!;
    [PluginService] public static IFramework Framework { get; private set; } = null!;
    [PluginService] public static ICommandManager Commands { get; private set; } = null!;
    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static IClientState ClientState { get; private set; } = null!;
    [PluginService] public static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] public static IToastGui ToastGui { get; private set; } = null!;
    [PluginService] public static IGameGui GameGui { get; private set; } = null!;
    [PluginService] public static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] public static IGameInteropProvider Hook { get; private set; } = null!;
    [PluginService] public static ITextureProvider Texture { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;
    [PluginService] public static INotificationManager Notification { get; private set; } = null!;
    [PluginService] public static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] public static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] public static IPlayerState PlayerState { get; private set; } = null!;

    public static Configuration Configuration { get; private set; } = null!;
    public static FileDialogManager FileDialogManager { get; private set; } = null!;

    public readonly WindowSystem WindowSystem = new("Submarine Tracker");
    public ConfigWindow ConfigWindow { get; init; }
    public MainWindow MainWindow { get; init; }
    public BuilderWindow BuilderWindow { get; init; }
    public LootWindow LootWindow { get; init; }
    public HelpyWindow HelpyWindow { get; init; }
    public ReturnOverlay ReturnOverlay { get; init; }
    public RouteOverlay RouteOverlay { get; init; }
    public NextOverlay NextOverlay { get; init; }
    public UnlockOverlay UnlockOverlay { get; init; }

    public static string PluginDir => PluginInterface.AssemblyLocation.DirectoryName!;

    private const string GithubIssue = "https://github.com/Infiziert90/SubmarineTracker/issues";
    private const string DiscordThread = "https://discord.com/channels/581875019861328007/1094255662860599428";
    private const string Crowdin = "https://crowdin.com/project/submarine-tracker";
    private const string KoFiLink = "https://ko-fi.com/infiii";
    private const string WebsiteLink = "https://xivstats.com/submarine";

    private readonly PluginCommandManager<Plugin> CommandManager;
    private readonly ServerBar ServerBar;

    public static DatabaseCache DatabaseCache = null!;
    public readonly Notify Notify;
    public readonly TrayNotify TrayNotify;
    public readonly NameConverter NameConverter;
    public static HookManager HookManager = null!;
    public static AllaganToolsConsumer AllaganToolsConsumer = null!;
    private readonly IpcProvider IpcProvider;

    private bool ShowIgnoredWarning = true;
    private bool ShowStorageMessage = true;
    private bool PendingUploadDisabledNotice;

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        // 舊鍵只在這裡讀一次：原本開著上傳或離線模式的人，登入後在聊天欄說明一次已停用。
        PendingUploadDisabledNotice = !Export.ThirdPartyUploadEnabled
                                      && !Configuration.UploadDisabledNoticeShown
                                      && (Configuration.UploadPermission || Configuration.WebhookOfflineMode);

        LanguageChanged(PluginInterface.UiLanguage);

        FileDialogManager = new FileDialogManager();

        // Is required by everything, so init it here
        DatabaseCache = new DatabaseCache();

        NameConverter = new NameConverter();
        TrayNotify = new TrayNotify();
        Notify = new Notify(this);

        HookManager = new HookManager();
        AllaganToolsConsumer = new AllaganToolsConsumer();
        IpcProvider = new IpcProvider();

        ConfigWindow = new ConfigWindow(this);
        MainWindow = new MainWindow(this);
        BuilderWindow = new BuilderWindow(this);
        LootWindow = new LootWindow(this);
        HelpyWindow = new HelpyWindow(this);

        ReturnOverlay = new ReturnOverlay(this);
        RouteOverlay = new RouteOverlay(this);
        NextOverlay = new NextOverlay(this);
        UnlockOverlay = new UnlockOverlay(this);

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(BuilderWindow);
        WindowSystem.AddWindow(LootWindow);
        WindowSystem.AddWindow(HelpyWindow);

        WindowSystem.AddWindow(ReturnOverlay);
        WindowSystem.AddWindow(RouteOverlay);
        WindowSystem.AddWindow(NextOverlay);
        WindowSystem.AddWindow(UnlockOverlay);

        CommandManager = new PluginCommandManager<Plugin>(this, Commands);
        ServerBar = new ServerBar(this);

        PluginInterface.UiBuilder.Draw += DrawUi;
        PluginInterface.UiBuilder.OpenMainUi += OpenTracker;
        PluginInterface.UiBuilder.OpenConfigUi += OpenConfig;
        PluginInterface.LanguageChanged += LanguageChanged;

        LoadFCOrder();

        Framework.Update += FrameworkUpdate;
        Framework.Update += Notify.NotifyLoop;
        ClientState.Login += StartupStorageMessage;

        if (ClientState.IsLoggedIn)
            StartupStorageMessage();

        // Try to init it last, just to make sure that loc actually loaded fine
        Helper.Initialize(this);

        var subDone = DatabaseCache.GetSubmarines().Any(s => s.IsDone());
        if (Configuration.OverlayOpen || (Configuration.OverlayStartUp && subDone))
            ReturnOverlay.IsOpen = true;
    }

    public void Dispose()
    {
        IpcProvider.Dispose();
        DatabaseCache.Dispose();

        WindowSystem.RemoveAllWindows();
        ConfigWindow.Dispose();
        MainWindow.Dispose();
        BuilderWindow.Dispose();
        LootWindow.Dispose();
        HelpyWindow.Dispose();

        ReturnOverlay.Dispose();
        RouteOverlay.Dispose();
        NextOverlay.Dispose();
        UnlockOverlay.Dispose();

        PluginInterface.UiBuilder.Draw -= DrawUi;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        PluginInterface.LanguageChanged -= LanguageChanged;

        CommandManager.Dispose();
        HookManager.Dispose();
        ServerBar.Dispose();

        ClientState.Login -= StartupStorageMessage;
        Framework.Update -= FrameworkUpdate;
        Framework.Update -= Notify.NotifyLoop;
        Notify.Dispose();
    }

    private void LanguageChanged(string langCode)
    {
        // TC quirk: the TC client's Dalamud reports UiLanguage "tw" — but "tw" is the
        // ISO 639-1 code for Twi, so new CultureInfo("tw") resolves to a culture with no
        // satellite assembly and every lookup silently falls back to English.
        // Map all Chinese/Taiwan language codes onto the zh satellite (Traditional content).
        try
        {
            Language.Culture = langCode.ToLowerInvariant() switch
            {
                "tw" or "zh" or "zh-tw" or "zh-hant" or "zh-cn" or "zh-hans" => new CultureInfo("zh-Hant"),
                _ => new CultureInfo(langCode),
            };
        }
        catch (CultureNotFoundException)
        {
            Language.Culture = CultureInfo.InvariantCulture;
        }
    }

    [Command("/stracker")]
    [HelpMessage("Opens the tracker")]
    private void OnCommand(string command, string args)
    {
        MainWindow.IsOpen ^= true;
    }

    [Command("/sbuilder")]
    [HelpMessage("Opens the builder")]
    private void OnBuilderCommand(string command, string args)
    {
        BuilderWindow.IsOpen ^= true;
    }

    [Command("/sloot")]
    [HelpMessage("Opens the custom loot overview\n/sloot copy - Export loot history to clipboard in CSV format using current settings")]
    private void OnLootCommand(string command, string args)
    {
        switch (args.Trim())
        {
            case "copy":
                LootWindow.ExportToClipboard();
                break;
            default:
                LootWindow.IsOpen ^= true;
                break;
        }
    }

    [Command("/shelpy")]
    [HelpMessage("Opens the helper window with lots of helpful information")]
    private void OnUnlockedCommand(string command, string args)
    {
        HelpyWindow.IsOpen ^= true;
    }

    [Command("/sconf")]
    [HelpMessage("Opens the config")]
    private void OnConfigCommand(string command, string args)
    {
        ConfigWindow.IsOpen ^= true;
    }

    [Command("/soverlay")]
    [HelpMessage("Opens the overlay")]
    private void OnOverlayCommand(string command, string args)
    {
        ReturnOverlay.IsOpen ^= true;

        Configuration.OverlayOpen ^= true;
        Configuration.Save();
    }

    private bool IsUpserting;
    private bool NeedsRefresh => IsUpserting || DatabaseCache.FCNeedsRefresh || DatabaseCache.SubsNeedRefresh;

    private const long WorkshopScanIntervalMs = 500;
    private long NextWorkshopScan;

    private unsafe void FrameworkUpdate(IFramework _)
    {
        var knownFCs = Interlocked.Exchange(ref DatabaseCache.PendingOrderCheck, null);
        if (knownFCs != null)
            EnsureFCOrderSafety(knownFCs);

        // Reload stale data
        if (DatabaseCache.NewData)
        {
            DatabaseCache.NewData = false;
            LoadFCOrder();
        }

        var local = ObjectTable.LocalPlayer;
        if (local == null)
            return;

        if (PendingUploadDisabledNotice)
            ShowUploadDisabledNotice();

        // Refresh inventory slot count
        Storage.GetFreeSlotCount();

        var instance = HousingManager.Instance();
        if (instance == null || instance->WorkshopTerritory == null)
        {
            ShowIgnoredWarning = true;
            ShowStorageMessage = true;
            return;
        }

        // 6.4 triggers HousingManager + WorkshopTerritory in Island Sanctuary
        if (Sheets.TerritorySheet.GetRow(ClientState.TerritoryType).TerritoryIntendedUse.RowId == 49)
            return;

        // Notify the user once about upload opt out
        if (Export.ThirdPartyUploadEnabled && Configuration.UploadNotification)
        {
            // User received the notice, so we schedule the first upload 1h after
            Configuration.UploadNotification = false;
            Configuration.UploadNotificationReceived = DateTime.Now.AddHours(1);
            Configuration.Save();

            ChatGui.Print(Utils.SuccessMessage(Language.TermsImportant));
            ChatGui.Print(Utils.SuccessMessage(Language.NotificationsUploadOptOut));
        }

        if (Configuration.IgnoredCharacters.ContainsKey(PlayerState.ContentId))
        {
            if (ShowIgnoredWarning)
            {
                Utils.AddNotification(Language.WarningsIgnoredCharacter, NotificationType.Warning, false);
                ShowIgnoredWarning = false;
            }

            return;
        }

        var fcId = GetFCId;
        if (fcId == 0)
            return;

        if (Configuration.ShowStorageMessage && ShowStorageMessage)
        {
            if (DatabaseCache.GetFreeCompanies().ContainsKey(fcId))
                SendStorageMessage(fcId);

            ShowStorageMessage = false;
        }

        ref var workshopData = ref instance->WorkshopTerritory->Submersible;

        BuilderWindow.VoyageInterfaceSelection = 0;
        if (Configuration.AutoSelectCurrent)
        {
            var current = workshopData.DataPointers[4];
            if (current.Value != null)
            {
                BuilderWindow.VoyageInterfaceSelection = current.Value->RegisterTime;
                if (BuilderWindow.CurrentBuild.Rank != current.Value->RankId)
                    BuilderWindow.CacheValid = false;
            }
        }

        // Rebuilding the subs allocates on every call; a dispatch, return or repair is a few UI steps
        // away from the next one, so looking twice a second loses nothing.
        if (NeedsRefresh || Environment.TickCount64 < NextWorkshopScan)
            return;
        NextWorkshopScan = Environment.TickCount64 + WorkshopScanIntervalMs;

        // idx is the position among occupied slots; the Submarine constructor reads that sub's parts by it.
        var possibleNewSubs = new List<Submarine>();
        var idx = 0;
        foreach (ref var sub in workshopData.Data)
            if (sub.RankId != 0)
                possibleNewSubs.Add(new Submarine(sub, idx++) {FreeCompanyId = fcId});

        if (possibleNewSubs.Count == 0)
            return;

        var orgSubs = DatabaseCache.GetSubmarines(fcId).ToList();
        if (Utils.SubmarinesEqual(orgSubs, possibleNewSubs))
            return;

        var fc = new FreeCompany
        {
            FreeCompanyId = fcId,
            Tag = local.CompanyTag.TextValue,
            CharacterName = local.Name.TextValue,
            World = local.HomeWorld.Value.Name.ExtractText(),
        };

        foreach (var submarineExploration in Sheets.ExplorationSheet)
        {
            fc.UnlockedSectors[submarineExploration.RowId] = HousingManager.IsSubmarineExplorationUnlocked((byte)submarineExploration.RowId);
            fc.ExploredSectors[submarineExploration.RowId] = HousingManager.IsSubmarineExplorationExplored((byte)submarineExploration.RowId);
        }

        foreach (ref var sub in workshopData.Data)
            if (sub.RankId != 0 && sub.ReturnTime != 0)
                Notify.CheckForDispatch(sub.RegisterTime, sub.ReturnTime);

        LoadFCOrder();
        IsUpserting = true;
        QueueUpsert(fc, possibleNewSubs);
    }

    // A method of its own: a lambda capturing FrameworkUpdate's locals would allocate its closure
    // at the top of FrameworkUpdate, i.e. on every frame.
    private void QueueUpsert(FreeCompany fc, List<Submarine> subs) => Task.Run(() =>
    {
        try
        {
            DatabaseCache.Database.UpsertFreeCompany(fc);
            foreach (var sub in subs)
                DatabaseCache.Database.UpsertSubmarine(sub);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error while upsert of fc and submarines");
        }
        finally
        {
            IsUpserting = false;
            DatabaseCache.FCNeedsRefresh = true;
            DatabaseCache.SubsNeedRefresh = true;
        }
    });

    public void Sync()
    {
        Storage.Refresh = true;
        LoadFCOrder();
    }

    private void StartupStorageMessage()
    {
        if (Configuration is { ShowStorageAtStartup: true, ShowStorageMessage: true })
        {
            Framework.RunOnTick(() =>
            {
                var fcId = GetFCId;
                if (DatabaseCache.GetFreeCompanies().ContainsKey(fcId))
                    SendStorageMessage(fcId);
            }, TimeSpan.FromSeconds(1));
        }
    }

    private void ShowUploadDisabledNotice()
    {
        PendingUploadDisabledNotice = false;
        Configuration.UploadDisabledNoticeShown = true;
        Configuration.Save();

        ChatGui.Print(Utils.SuccessMessage(Language.NotificationsThirdPartyUploadDisabled));
    }

    private void SendStorageMessage(ulong fcId)
    {
        var status = Storage.CheckLeftovers(DatabaseCache.GetSubmarines().Where(s => s.FreeCompanyId == fcId));
        if (status is { Voyages: > -1, Repairs: > -1 })
        {
            if (status is { Voyages: 0, Repairs: 0 })
                ChatGui.Print(Utils.ErrorMessage(Language.StorageBoth));
            else if (status.Voyages == 0)
                ChatGui.Print(Utils.ErrorMessage(Language.StorageNoTanks));
            else if (status.Repairs == 0)
                ChatGui.Print(Utils.ErrorMessage(Language.StorageNoKits));
            else
                ChatGui.Print(Utils.SuccessMessage(Language.StorageAllOkay.Format(status.Voyages, status.Repairs)));
        }
    }

    public static void IssuePage() => Util.OpenLink(GithubIssue);
    public static void DiscordSupport() => Util.OpenLink(DiscordThread);
    public static void Kofi() => Util.OpenLink(KoFiLink);
    public static void Website() => Util.OpenLink(WebsiteLink);
    public static void LocHelp() => Util.OpenLink(Crowdin);

    #region Draws

    private void DrawUi()
    {
        WindowSystem.Draw();
        FileDialogManager.Draw();
    }

    public void OpenTracker() => MainWindow.Toggle();
    public void OpenBuilder() => BuilderWindow.Toggle();
    public void OpenLoot() => LootWindow.Toggle();
    public void OpenHelpy() => HelpyWindow.Toggle();
    public void OpenOverlay() => ReturnOverlay.Toggle();
    public void OpenConfig() => ConfigWindow.Toggle();
    #endregion

    /// <summary>
    /// 目前部隊的 Id;取不到時回 0。
    /// </summary>
    /// <remarks>InfoProxyFreeCompany 走 InfoModule 鏈(UIModule／InfoModule 皆可能為 null,proxy 未註冊時 GetInfoProxyById 也回 null),
    /// 未登入／登出瞬間裸解參考就是 AccessViolation,而 AVE 在 .NET Core 是 corrupted-state exception,呼叫端的 try/catch 完全攔不到。
    /// <para>
    /// 回 0 不是新造的哨兵值:沒有部隊的玩家本來就是 0,而 FrameworkUpdate 本來就有 `if (fcId == 0) return;`。
    /// 唯讀消費點全都安全退化:TryGetValue／ContainsKey 落空、GetValueOrDefault 回 FakeFC、GetSubmarines(0) 回空陣列;
    /// 用這個 Id 當鍵的疊加層(Route／Next／Unlock)一律 TryGetValue,落空就不畫。
    /// ⚠️ 唯一會把這個值寫進資料庫的是 HookManager 的戰利品寫入,那裡另外明確擋掉 0。
    /// </para>
    /// </remarks>
    public static unsafe ulong GetFCId
    {
        get
        {
            var freeCompany = InfoProxyFreeCompany.Instance();
            return freeCompany == null ? 0 : freeCompany->Id;
        }
    }

    /// <summary>不隱藏、且目前公會快取裡有資料的公會，依使用者排的順序。</summary>
    public static IEnumerable<ulong> GetFCOrderWithoutHidden()
    {
        var known = DatabaseCache.GetFreeCompanies();
        return Configuration.ManagedFCs.Where(status => !status.Hidden && known.ContainsKey(status.Id)).Select(status => status.Id);
    }

    /// <summary>公會選單用的名稱；快取裡暫時沒有這個公會時顯示「未知」，不擲。</summary>
    public string GetFCNameOrUnknown(ulong id)
        => DatabaseCache.TryGetFC(id, out var fc) ? NameConverter.GetName(fc) : Language.TermsUnknown;

    /// <summary>
    /// 公會在管理清單裡被標成隱藏時為真；不在清單裡算沒隱藏。每幀可呼叫、不配置。
    /// </summary>
    public static bool IsFCHidden(ulong id)
    {
        foreach (var (fcId, hidden) in Configuration.ManagedFCs)
            if (fcId == id)
                return hidden;

        return false;
    }

    public static void LoadFCOrder()
    {
        var changed = false;
        foreach (var id in DatabaseCache.GetFreeCompanies().Keys)
        {
            if (Configuration.ManagedFCs.All(status => status.Id != id))
            {
                changed = true;
                Configuration.ManagedFCs.Add((id, false));
            }
        }

        if (changed)
            Configuration.Save();
    }

    // 只在框架執行緒、拿一次完整且非空的公會讀取結果呼叫（見 DatabaseCache.PendingOrderCheck）。
    private static void EnsureFCOrderSafety(Dictionary<ulong, FreeCompany> knownFCs)
    {
        var notSafe = false;
        foreach (var status in Configuration.ManagedFCs.ToArray())
        {
            if (!knownFCs.ContainsKey(status.Id))
            {
                notSafe = true;
                Configuration.ManagedFCs.Remove(status);
            }
        }

        if (notSafe)
            Configuration.Save();
    }

    public static void UploadLoot(Loot loot)
    {
        if (!Export.ThirdPartyUploadEnabled)
            return;

        if (Configuration.UploadPermission)
        {
            // Check that the user had enough time to opt out after notification
            if (Configuration.UploadNotificationReceived > DateTime.Now)
                return;

            Task.Run(() => Export.UploadLoot(loot));
        }
    }

    public static void UploadNotify(Export.SubNotify notify)
    {
        if (!Export.ThirdPartyUploadEnabled)
            return;

        if (Configuration.UploadPermission)
        {
            // Check that the user had enough time to opt out after notification
            if (Configuration.UploadNotificationReceived > DateTime.Now)
                return;

            Task.Run(() => Export.UploadNotify(notify));
        }
    }

    public static (ulong Id, bool Hidden) GetManagedFCOrDefault(int index)
    {
        return Configuration.ManagedFCs.ElementAtOrDefault(index);
    }
}
