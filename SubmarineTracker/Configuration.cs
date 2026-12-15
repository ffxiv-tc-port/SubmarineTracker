using System.IO;
using Dalamud.Configuration;
using Newtonsoft.Json;
using SubmarineTracker.Data;
using SubmarineTracker.Windows;

namespace SubmarineTracker;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    public NameOptions NameOption = NameOptions.Default;

    public bool ShowExtendedPartsList = false;
    public bool ShowTimeInOverview = true;
    public bool UseDateTimeInstead = false;
    public bool ShowBothOptions = false;
    public bool ShowRouteInOverview = true;
    public bool ShowOnlyLowest = true;
    public bool ShowPrediction = true;
    public bool UserResize = false;
    public bool ShowAll = true;
    public bool ShowRouteInAll = false;
    public bool ShowDateInAll = false;

    public bool PreventEscapeClosing = true;

    public bool ShowDtrEntry = false;
    public bool DtrShowOverlayNumbers = true;
    public bool DtrShowSubmarineName = true;
    public bool DtrShowInventorySlots = true;

    public bool ShowOnlyCurrentFC = false;
    public bool AutoSelectCurrent = true;
    public bool ShowRouteOverlay = true;
    public bool MaximizeDuration = true;
    public int HighestLevel = 90;
    public bool ShowNextOverlay = true;
    public bool ShowUnlockOverlay = true;
    public bool MainRouteAutoInclude = true;

    // 索引＝SubmarinePart 列號 - 1；只有勾了「只用可用部件」的求解器才看它。
    public bool[] AvailableShipParts = Enumerable.Repeat(true, PartPool.Count).ToArray();
    public bool RestrictShipSolverParts = false;
    public bool RestrictLevelingSolverParts = false;
    public LevelingObjective LevelingObjective = LevelingObjective.Default;

    public bool CalculateOnInteraction = false;
    public DurationLimit DurationLimit = DurationLimit.None;
    public int CustomHour = 42;
    public int CustomMinute = 30;

    public bool NotifyForAll = true;
    public Dictionary<string, bool> NotifyFCSpecific = new();
    public bool NotifyForReturns = true;
    public bool NotifyForRepairs = true;
    public bool ShowRepairToast = true;
    public bool ShowStorageMessage = true;
    public bool ShowStorageAtStartup = false;
    public bool TrayNotification = false;

    public bool WebhookOfflineMode = false;
    public bool WebhookDispatch = true;
    public bool WebhookReturn = true;
    public string WebhookUrl = string.Empty;
    public ulong WebhookMention = 0;
    public ulong WebhookRoleMention = 0;

    public bool OverlayOpen = false;
    public bool OverlayStartUp = false;
    public bool OverlayAlwaysOpen = false;
    public bool OverlayFirstReturn = false;
    public bool OverlayShowDate = false;
    public bool OverlayOnlyReturned = false;
    public bool OverlaySort = false;
    public bool OverlaySortReverse = false;
    public bool OverlayLockSize = false;
    public bool OverlayLockLocation = false;
    public bool OverlayShowRank = false;
    public bool OverlayShowBuild = false;
    public bool OverlayHoldClosed = false;
    public bool OverlayAutoExpandCollapseFCs = false;
    public bool OverlayTitleTime = false;
    public bool OverlayNoHidden = true;
    public Vector4 OverlayAllDone = Helper.CustomFullyDone;
    public Vector4 OverlayPartlyDone = Helper.CustomPartlyDone;
    public Vector4 OverlayNoneDone = Helper.CustomOnRoute;

    public bool ExcludeLegacy = false;
    public Dictionary<string, Dictionary<uint, int>> CustomLootProfiles = new() {{ "Default", new Dictionary<uint, int>() }};
    public DateLimit DateLimit = DateLimit.None;

    public bool ExportExcludeDate = true;
    public bool ExportExcludeHash;
    public string ExportOutputPath = string.Empty;

    public bool UploadNotification = true;
    public DateTime UploadNotificationReceived = DateTime.MaxValue;
    public bool UploadPermission = false;
    // Upload*／WebhookOfflineMode 在 Export.ThirdPartyUploadEnabled 關著時不讀（只在載入時判要不要印停用說明），
    // 留著保存使用者原本的選擇；這個旗標記錄停用說明已印過。
    public bool UploadDisabledNoticeShown = false;

    public Dictionary<ulong, string> IgnoredCharacters = new();

    public Dictionary<string, Build.RouteBuild> SavedBuilds = new();

    public List<(ulong Id, bool Hidden)> ManagedFCs = [];

    [JsonIgnore]
    public static readonly JsonSerializerSettings SerializerSettings = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    /// <summary>
    /// 載入後只呼叫一次，其他地方不再檢查：集合與字串不是 null、收藏一定有 Default、
    /// 已存配置一定有航點清單、可用部件長度正確且每個部位至少一格。
    /// </summary>
    internal Configuration SanitizeAfterLoad()
    {
        NotifyFCSpecific ??= new();
        IgnoredCharacters ??= new();
        SavedBuilds ??= new();
        CustomLootProfiles ??= new();
        ManagedFCs ??= [];
        WebhookUrl ??= string.Empty;
        ExportOutputPath ??= string.Empty;

        CustomLootProfiles.TryAdd("Default", new Dictionary<uint, int>());
        foreach (var (name, items) in CustomLootProfiles.ToArray())
            CustomLootProfiles[name] = items ?? new Dictionary<uint, int>();

        foreach (var (id, name) in IgnoredCharacters.ToArray())
            IgnoredCharacters[id] = name ?? string.Empty;

        foreach (var (name, build) in SavedBuilds.ToArray())
            if (build.Sectors == null)
                SavedBuilds[name] = build with { Sectors = [] };

        PartPool.Sanitize(this);
        return this;
    }

    public void Save()
    {
        WriteAllTextSafe(Plugin.PluginInterface.ConfigFile.FullName, JsonConvert.SerializeObject(this, Formatting.Indented, SerializerSettings));
    }

    internal static void WriteAllTextSafe(string path, string text)
    {
        try
        {
            var str = path + ".tmp";
            if (File.Exists(str))
                File.Delete(str);

            File.WriteAllText(str, text);
            File.Move(str, path, true);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Unable to write config file");
        }
    }
}