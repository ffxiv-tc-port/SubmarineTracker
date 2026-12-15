using System.Threading;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.Interop;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using SubmarineTracker.Data;

namespace SubmarineTracker;

public class DatabaseCache : IDisposable
{
    private const long ShortDelay = 5_000; // 5s;
    private const long LongDelay = 30_000; // 30s;

    public readonly Database Database = new();

    private Loot[] Loot = [];
    private Submarine[] Submarines = [];
    private Dictionary<ulong, FreeCompany> FreeCompanies = [];

    // Build from data
    private Dictionary<ulong, Dictionary<uint, Dictionary<Item, int>>> AllLoot = new();
    private Dictionary<ulong, Dictionary<DateTime, Dictionary<Item, int>>> TimeLoot = new();

    private long FCRefresh;
    private long SubRefresh;
    private long LootRefresh;

    private long LootCounter = -1;

    // Change token taken just before the read that produced the cached array/dictionary; published
    // together with it under ReadAtLock. null = unknown, so the next timed check reads again.
    private readonly object ReadAtLock = new();
    private ChangeToken? SubsReadAt;
    private ChangeToken? FCReadAt;

    public bool NewData;

    /// <summary>
    /// 一次完整（沒有略過任何列）且非空的公會讀取結果，等框架執行緒拿去清理公會順序；用 Interlocked.Exchange 取走。
    /// 讀取失敗或不完整時不放，免得把暫時讀不到的公會從順序與隱藏設定裡刪掉。
    /// </summary>
    public Dictionary<ulong, FreeCompany>? PendingOrderCheck;

    public bool FCNeedsRefresh;
    public bool SubsNeedRefresh;

    public DatabaseCache()
    {
        var token = TryGetChangeToken();
        RefreshLoot();
        RefreshSubmarines(token);
        RefreshFreeCompanies(token);

        FCRefresh = Environment.TickCount64;
        SubRefresh = Environment.TickCount64;
        LootRefresh = Environment.TickCount64;
    }

    public void Dispose()
    {
        Database.Dispose();
        GC.SuppressFinalize(this);
    }

    public Loot[] GetLoot()
    {
        CheckLoot();

        return Loot;
    }

    public Dictionary<uint, Dictionary<Item, int>> GetFCAllLoot(ulong id)
    {
        CheckLoot();

        AllLoot.TryGetValue(id, out var dict);
        return dict ?? [];
    }

    public Dictionary<DateTime, Dictionary<Item, int>> GetFCTimeLoot(ulong id)
    {
        CheckLoot();

        TimeLoot.TryGetValue(id, out var dict);
        return dict ?? new();
    }

    public Submarine[] GetSubmarines()
    {
        CheckSubmarines();

        return Submarines;
    }

    public Submarine[] GetSubmarines(ulong id)
    {
        return GetSubmarines().Where(s => s.FreeCompanyId == id).ToArray();
    }

    public Dictionary<ulong, FreeCompany> GetFreeCompanies()
    {
        CheckFreeCompany();

        return FreeCompanies;
    }

    public bool TryGetFC(ulong id, out FreeCompany fc)
    {
        CheckFreeCompany();

        var ok = FreeCompanies.TryGetValue(id, out var returnedFC);
        fc = returnedFC ?? new FreeCompany();

        return ok;
    }

    public (FreeCompany Fc, Submarine[] Subs) GetFcAndSubs(ulong id)
        => (GetFreeCompanies()[id], GetSubmarines(id));

    private void CheckLoot()
    {
        if (LootRefresh < Environment.TickCount64)
        {
            LootRefresh = Environment.TickCount64 + LongDelay;
            var counter = TryGetLootCounter();
            if (counter != -1 && LootCounter == counter)
                return;

            Task.Run(RefreshLoot);
        }
    }

    private void RefreshLoot()
    {
        try
        {
            LootCounter = Database.GetCounter("Loot");

            var result = Database.GetLoot();

            var allDict = new Dictionary<ulong, Dictionary<uint, Dictionary<Item, int>>>();
            foreach (var point in Voyage.PossiblePoints)
            {
                foreach (var loot in result.Where(loot => loot.Sector == point.RowId && (!Plugin.Configuration.ExcludeLegacy || loot.Valid)))
                {
                    var fc = allDict.GetOrCreate(loot.FreeCompanyId);

                    var lootList = fc.GetOrCreate(point.RowId);
                    if (!lootList.TryAdd(loot.PrimaryItem, loot.PrimaryCount))
                        lootList[loot.PrimaryItem] += loot.PrimaryCount;

                    if (!loot.ValidAdditional)
                        continue;

                    if (!lootList.TryAdd(loot.AdditionalItem, loot.AdditionalCount))
                        lootList[loot.AdditionalItem] += loot.AdditionalCount;
                }
            }

            var timeDict = new Dictionary<ulong, Dictionary<DateTime, Dictionary<Item, int>>>();
            foreach (var point in Voyage.PossiblePoints)
            {
                foreach (var (date, loot) in result.Where(loot => loot.Sector == point.RowId && (!Plugin.Configuration.ExcludeLegacy || loot.Valid)).Select(loot => new LootWithDate(loot.Date, loot)))
                {
                    var fc = timeDict.GetOrCreate(loot.FreeCompanyId);

                    var lootList = fc.GetOrCreate(date);
                    if (!lootList.TryAdd(loot.PrimaryItem, loot.PrimaryCount))
                        lootList[loot.PrimaryItem] += loot.PrimaryCount;

                    if (!loot.ValidAdditional)
                        continue;

                    if (!lootList.TryAdd(loot.AdditionalItem, loot.AdditionalCount))
                        lootList[loot.AdditionalItem] += loot.AdditionalCount;
                }
            }

            Thread.MemoryBarrier();
            Loot = result;
            AllLoot = allDict;
            TimeLoot = timeDict;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Unable to refresh loot data");
        }
    }

    // -1＝讀不到計數（例外或沒有那一列），呼叫端視同有變化。這裡在繪製路徑上，不能擲。
    private long TryGetLootCounter()
    {
        try
        {
            return Database.GetCounter("Loot");
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "Unable to read the loot counter");
            return -1;
        }
    }

    // A failed token read counts as "changed": that check then reads exactly as it did before tokens.
    private ChangeToken? TryGetChangeToken()
    {
        try
        {
            return Database.GetChangeToken();
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "Unable to read the database change token");
            return null;
        }
    }

    private bool AlreadyRead(ChangeToken? token, ref ChangeToken? readAt)
    {
        lock (ReadAtLock)
            return token != null && token == readAt;
    }

    private void CheckSubmarines()
    {
        if (SubsNeedRefresh || SubRefresh < Environment.TickCount64)
        {
            SubRefresh = Environment.TickCount64 + ShortDelay;
            var forced = SubsNeedRefresh;
            SubsNeedRefresh = false;

            var token = TryGetChangeToken();
            if (!forced && AlreadyRead(token, ref SubsReadAt))
                return;

            QueueSubmarineRefresh(token);
        }
    }

    // Own method so the closure is only allocated when a read is actually queued.
    private void QueueSubmarineRefresh(ChangeToken? token) => Task.Run(() => RefreshSubmarines(token));

    private void RefreshSubmarines(ChangeToken? token)
    {
        try
        {
            var result = Database.GetSubmarines();

            Thread.MemoryBarrier();
            lock (ReadAtLock)
            {
                Submarines = result;
                SubsReadAt = token;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Unable to refresh submarine data");
        }
    }

    private void CheckFreeCompany()
    {
        if (!FCNeedsRefresh && FCRefresh >= Environment.TickCount64)
            return;

        FCRefresh = Environment.TickCount64 + ShortDelay;
        var forced = FCNeedsRefresh;
        FCNeedsRefresh = false;

        var token = TryGetChangeToken();
        if (!forced && AlreadyRead(token, ref FCReadAt))
            return;

        QueueFreeCompanyRefresh(token);
    }

    private void QueueFreeCompanyRefresh(ChangeToken? token) => Task.Run(() => RefreshFreeCompanies(token));

    private void RefreshFreeCompanies(ChangeToken? token)
    {
        try
        {
            var result = Database.GetFreeCompanies(out var skipped).ToDictionary(f => f.FreeCompanyId, f => f);

            var countChanged = result.Count != FreeCompanies.Count;

            Thread.MemoryBarrier();
            lock (ReadAtLock)
            {
                FreeCompanies = result;
                FCReadAt = token;
            }

            // Reload FC order if needed. 換上新資料之後才舉旗，也不放下還沒處理的旗：框架執行緒看到旗就讀一次清單。
            if (countChanged)
                NewData = true;

            if (skipped == 0 && result.Count != 0)
                Interlocked.Exchange(ref PendingOrderCheck, result);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Unable to refresh freecompany data");
        }
    }
}

public record LootWithDate(DateTime Date, Loot Loot);

public record FreeCompany
{
    public ulong FreeCompanyId;
    public string Tag = "";
    public string World = "";
    public string CharacterName = "";

    public Dictionary<uint, bool> UnlockedSectors = new();
    public Dictionary<uint, bool> ExploredSectors = new();

    public static FreeCompany CreateFakeFC()
    {
        var fake = new FreeCompany
        {
            FreeCompanyId = 0,
            Tag = "Fake",
            CharacterName = "Fake",
            World = "Fake",
        };

        foreach (var sector in Sheets.ExplorationSheet)
        {
            fake.UnlockedSectors.Add(sector.RowId, true);
            fake.ExploredSectors.Add(sector.RowId, true);
        }

        return fake;
    }
}

public record Submarine
{
    public ulong FreeCompanyId;

    public string Name = "";
    public ushort Rank;

    public ushort Hull;
    public ushort Stern;
    public ushort Bow;
    public ushort Bridge;

    public uint CExp;
    public uint NExp;

    public uint Register;
    public uint Return;
    public DateTime ReturnTime = DateTime.UnixEpoch;
    public List<uint> Points = [];

    public ushort HullDurability = 30000;
    public ushort SternDurability = 30000;
    public ushort BowDurability = 30000;
    public ushort BridgeDurability = 30000;

    public Submarine() {}

    public Submarine(uint returnTime)
    {
        Return = returnTime;
    }

    public unsafe Submarine(HousingWorkshopSubmersibleSubData data, int idx)
    {
        Name = new ReadOnlySeStringSpan(data.Name.GetPointer(0)).ExtractText();
        Rank = data.RankId;
        Hull = data.HullId;
        Stern = data.SternId;
        Bow = data.BowId;
        Bridge = data.BridgeId;
        CExp = data.CurrentExp;
        NExp = data.NextLevelExp;

        Register = data.RegisterTime;
        Return = data.ReturnTime;
        ReturnTime = data.GetReturnTime();

        foreach (var point in data.CurrentExplorationPoints)
            if (point > 0)
                Points.Add(point);

        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
                return;

            var offset = idx == 0 ? 0 : 5 * idx;

            HullDurability = manager->GetInventoryContainer(InventoryType.HousingInteriorPlacedItems2)->GetInventorySlot(0 + offset)->Condition;
            SternDurability = manager->GetInventoryContainer(InventoryType.HousingInteriorPlacedItems2)->GetInventorySlot(1 + offset)->Condition;
            BowDurability = manager->GetInventoryContainer(InventoryType.HousingInteriorPlacedItems2)->GetInventorySlot(2 + offset)->Condition;
            BridgeDurability = manager->GetInventoryContainer(InventoryType.HousingInteriorPlacedItems2)->GetInventorySlot(3 + offset)->Condition;
        }
        catch
        {
            Plugin.Log.Warning("Unable to read submarine conditions");
        }
    }

    public string Identifier() => Build.FullIdentifier();
    private string GetPartName(ushort partId) => Sheets.ItemSheet.GetRow(Submarines.PartIdToItemId[partId]).Name.ExtractText();
    private uint GetIconId(ushort partId) => Sheets.ItemSheet.GetRow(Submarines.PartIdToItemId[partId]).Icon;

    #region parts
    public string HullName => GetPartName(Hull);
    public string SternName => GetPartName(Stern);
    public string BowName => GetPartName(Bow);
    public string BridgeName => GetPartName(Bridge);

    public uint HullIconId => GetIconId(Hull);
    public uint SternIconId => GetIconId(Stern);
    public uint BowIconId => GetIconId(Bow);
    public uint BridgeIconId => GetIconId(Bridge);

    public double HullCondition => HullDurability / 300.0;
    public double SternCondition => SternDurability / 300.0;
    public double BowCondition => BowDurability / 300.0;
    public double BridgeCondition => BridgeDurability / 300.0;

    public bool NoRepairNeeded => HullDurability > 0 && SternDurability > 0 && BowDurability > 0 && BridgeDurability > 0;
    public IEnumerable<(ushort Part, ushort Condition)> PartConditions => [(Hull, HullDurability), (Stern, SternDurability), (Bow, BowDurability), (Bridge, BridgeDurability)];

    public double LowestCondition()
    {
        var lowest = PredictDurability();
        return lowest > 0 ? lowest / 300.0 : 0;
    }

    public Build.SubmarineBuild Build => new(this);

    // Credits: https://docs.google.com/spreadsheets/d/e/2PACX-1vTy99IDOlZ48efiFunLGMtZ-_fcfy4Z0Y_GqnL_1dvL7PmH0u7N_op5dysh0U4bVhKaLMHGuGlBf8zq/pubhtml#
    public int PredictDurability()
    {
        var lowest = 30000;
        foreach (var (part, durability) in PartConditions)
        {
            // PartConditions 與 Points 都是從 SQLite 回讀的持久化值，id 不保證存在於本地
            // 資料表；裸 GetRow 查不到就擲例外，而這個方法在主視窗與返航疊加層的 Draw
            // 路徑上。查不到的零件／海域直接略過，寧可預測值偏樂觀也不要讓視窗只剩錯誤訊息。
            if (!Sheets.PartSheet.TryGetRow(part, out var partRow))
                continue;

            int damaged = durability;
            foreach (var sector in Points)
                if (Sheets.ExplorationSheet.TryGetRow(sector, out var sectorRow))
                    damaged -= (335 + sectorRow.RankReq - partRow.Rank) * 7;

            if (lowest > damaged)
                lowest = damaged;
        }

        return lowest;
    }

    public int CalculateUntilRepair()
    {
        var dmg = VoyageDamage();
        if (dmg == 1)
            return -1;

        var voyages = 0;
        var health = 30000;
        while (health > 0)
        {
            voyages += 1;
            health -= dmg;
        }

        return voyages;
    }

    public int VoyageDamage()
    {
        var highestDamage = 1;
        foreach (var (part, _) in PartConditions)
        {
            // 同 PredictDurability：持久化的零件／海域 id 查不到就略過，不要擲例外。
            if (!Sheets.PartSheet.TryGetRow(part, out var partRow))
                continue;

            var damaged = 0;
            foreach (var sector in Points)
                if (Sheets.ExplorationSheet.TryGetRow(sector, out var sectorRow))
                    damaged += (335 + sectorRow.RankReq - partRow.Rank) * 7;

            if (highestDamage < damaged)
                highestDamage = damaged;
        }

        return highestDamage;
    }

    public (uint Rank, double Exp) PredictExpGrowth()
    {
        // Rank 是從 SQLite 回讀的持久化值，不保證存在於本地的 SubmarineRank 表；
        // 裸 GetRow 查不到就擲例外，而這個方法在 Draw 路徑上。
        // 查不到時回既有的「新潛艇、尚無航程」那個回傳形狀。
        if (!Sheets.RankSheet.TryGetRow(Rank, out var currentRank))
            return (Rank, 0.0);

        var leftover = CExp + Sectors.CalculateExpForSectors(Voyage.ToExplorationArray(Points), Build);

        // This happens whenever the user has a new sub with no voyage
        if (leftover == 0)
            return (Rank, 0.0);

        while (leftover > 0)
        {
            if (currentRank.RowId == Sheets.LastRank)
                break;

            if (leftover > currentRank.ExpToNext)
            {
                // 持久化的 Rank 若已超過 LastRank，上面那個 == 比較永遠不會成立，
                // RowId + 1 會一路走出表尾。先驗再扣，讓 leftover 與 currentRank 保持一致。
                if (!Sheets.RankSheet.TryGetRow(currentRank.RowId + 1, out var nextRank))
                    break;

                leftover -= currentRank.ExpToNext;
                currentRank = nextRank;
            }
            else
            {
                break;
            }
        }

        return currentRank.RowId < Sheets.LastRank
                   ? (currentRank.RowId, (double) leftover / currentRank.ExpToNext * 100.0)
                   : (Sheets.LastRank, 100.0);
    }
    #endregion

    public bool IsValid() => Rank > 0;
    public bool ValidExpRange() => NExp > 0;
    public bool IsOnVoyage() => Points.Count != 0;
    public bool IsDone() => LeftoverTime().TotalSeconds < 0;
    public TimeSpan LeftoverTime() => ReturnTime - DateTime.Now.ToUniversalTime();

    #region equals
    public bool VoyageEqual(List<uint> l, List<uint> r) => l.SequenceEqual(r);

    #pragma warning disable CS8851 // Doesn't need GetHashCode
    public virtual bool Equals(Submarine? other)
    {
        if (ReferenceEquals(null, other))
            return false;
        if (ReferenceEquals(this, other))
            return true;

        return Return == other.Return && Register == other.Register && Name == other.Name &&
               Rank == other.Rank && Hull == other.Hull && Stern == other.Stern && Bow == other.Bow &&
               Bridge == other.Bridge && CExp == other.CExp && HullDurability == other.HullDurability &&
               SternDurability == other.SternDurability && BowDurability == other.BowDurability &&
               BridgeDurability == other.BridgeDurability && VoyageEqual(Points, other.Points);
    }
    #pragma warning restore CS8851
    #endregion
}

public record Loot
{
    public ulong FreeCompanyId;
    public uint Register;
    public uint Return;

    public bool Valid;
    public int Rank;
    public int Surv;
    public int Ret;
    public int Fav;

    public uint PrimarySurvProc;
    public uint AdditionalSurvProc;
    public uint PrimaryRetProc;
    public uint AdditionalRetProc;
    public uint FavProc;

    public uint Sector;
    public uint Unlocked;

    public uint Primary;
    public ushort PrimaryCount;
    public bool PrimaryHQ;

    public uint Additional;
    public ushort AdditionalCount;
    public bool AdditionalHQ;
    public DateTime Date = DateTime.MinValue;

    public Loot() {}

    public Loot(Build.SubmarineBuild build, HousingWorkshopSubmarineGathered data)
    {
        Valid = true;

        Rank = (int) build.Bonus.RowId;
        Surv = build.Surveillance;
        Ret = build.Retrieval;
        Fav = build.Favor;

        Sector = data.Point;
        Unlocked = data.UnlockedPoint;

        Primary = data.ItemIdPrimary;
        PrimaryCount = data.ItemCountPrimary;
        PrimaryHQ = data.ItemHQPrimary;
        PrimarySurvProc = data.SurveyLinePrimary;
        PrimaryRetProc = data.YieldLinePrimary;

        Additional = data.ItemIdAdditional;
        AdditionalCount = data.ItemCountAdditional;
        AdditionalHQ = data.ItemHQAdditional;
        AdditionalSurvProc = data.SurveyLineAdditional;
        AdditionalRetProc = data.YieldLineAdditional;
        FavProc = data.FavorLine;

        Date = DateTime.Now;

        Plugin.UploadLoot(this);
    }

    public Item PrimaryItem => Sheets.ItemSheet.GetRow(Primary);
    public Item AdditionalItem => Sheets.ItemSheet.GetRow(Additional);
    public bool ValidAdditional => Additional > 0;
}
