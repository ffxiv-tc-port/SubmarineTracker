using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using SubmarineTracker.Data;
using SubmarineTracker.Resources;
using static SubmarineTracker.Utils;

namespace SubmarineTracker.Windows.Builder;

public partial class BuilderWindow
{
    private ExcelSheetSelector<SubmarineExploration>.ExcelSheetPopupOptions LevelingAllowedPopupOptions = null!;
    private CancellationTokenSource CancelSource = new();
    private Thread? Thread;

    private int TargetRank = 85;

    private int SwapAfter = 1;

    private int PossibleBuilds;
    private int Progress;
    private int ProgressRank;

    private bool IgnoreBuild;
    private bool IgnoreShark;
    private bool IgnoreUnmodded;

    private bool Processing;
    private DateTime StartTime;
    private DateTime ProgressStartTime;

    // 按下計算時在框架執行緒抄好，計算執行緒只讀這些：它不讀遊戲記憶體、不碰共用資料庫連線。
    // LevelingPool null＝不限制部件。
    private bool[]? LevelingPool;
    private LevelingObjective LevelingRunObjective;
    private uint[] LevelingUnlocked = [];

    private enum LevelingOutcome { Success, Cancelled, NoBuilds, Failed }

    // 上一次計算的結果種類；Failed 已記 Error。下次按計算時重設。
    private LevelingOutcome LastLevelingOutcome = LevelingOutcome.Success;
    private uint[] LevelingAllowed = [];
    private (int Rank, string Build) LevelingStart = (0, "");

    private Dictionary<int, Journey> LastCalc = new();
    private (string Limit, bool IgnoreBuild, bool IgnoreUnlocks, bool MaximizeDurationLimit, LevelingObjective Objective) LastOptions = ("", false, false, false, LevelingObjective.Default);

    private bool AllowedChanged;
    private readonly List<uint> AllowedSectors = [];

    private void InitializeLeveling()
    {
        LevelingAllowedPopupOptions = new ExcelSheetSelector<SubmarineExploration>.ExcelSheetPopupOptions
        {
            FormatRow = e => $"{MapToThreeLetter(e.RowId, true)} - {NumToLetter(e.RowId, true)}. {UpperCaseStr(e.Destination)} (Rank {e.RankReq})",
            FilteredSheet = Sheets.ExplorationSheet.Where(r => r is { RankReq: > 0, StartingPoint: false }).Where(r => !AllowedSectors.Contains(r.RowId))
        };
    }

    private bool LevelingTab()
    {
        using var tabItem = ImRaii.TabItem($"{Language.BuilderTabLeveling}##Leveling");
        if (!tabItem.Success)
            return false;

        var avail = ImGui.GetContentRegionAvail().X;
        var width = avail / 2;
        var longText = ImGui.CalcTextSize(Language.BuilderLevelingButtonStopCalculate).X + (20.0f * ImGuiHelpers.GlobalScale);

        Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.TermsBuild}: {(!IgnoreBuild ? $"{CurrentBuild} ({Language.TermsRank} {CurrentBuild.Rank})" : $"{Language.TermsAll}")}");
        ImGui.SetNextItemWidth(width);
        ImGui.SliderInt("##targetRank", ref TargetRank, 15, (int)Sheets.LastRank, $"{Language.TermsTargetRank} %d");
        ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipTarget);
        ImGui.SameLine(0, 20.0f * ImGuiHelpers.GlobalScale);
        if (ImGui.Button(Language.BuilderLevelingButtonCalculate, new Vector2(longText, 0)))
        {
            CancelSource.Cancel();
            Thread?.Join();
            CancelSource = new CancellationTokenSource();
            LevelingPool = Plugin.Configuration.RestrictLevelingSolverParts ? PartPool.Sanitize(Plugin.Configuration).ToArray() : null;
            LevelingRunObjective = Plugin.Configuration.LevelingObjective;
            var fcSub = Plugin.DatabaseCache.GetFreeCompanies().GetValueOrDefault(Plugin.GetFCId, FakeFC);
            LevelingUnlocked = fcSub.UnlockedSectors.Where(pair => pair.Value).Select(pair => pair.Key).ToArray();
            LevelingAllowed = AllowedSectors.ToArray();
            LevelingStart = (CurrentBuild.Rank, CurrentBuild.ToString());
            LastLevelingOutcome = LevelingOutcome.Success;
            LastCalc = new Dictionary<int, Journey>();
            StartTime = DateTime.Now;
            ProgressStartTime = DateTime.Now;
            Thread = new Thread(DoThingsOffThread);
            Thread.SetApartmentState(ApartmentState.MTA);
            Thread.Start();
        }

        ImGui.SetNextItemWidth(width);
        ImGui.SliderInt("##swapAfter", ref SwapAfter, 1, 10, $"{Language.TermsSwapAfter} %d");
        ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipSwap);
        ImGui.SameLine(0, 20.0f * ImGuiHelpers.GlobalScale);
        if (ImGui.Button(Language.BuilderLevelingButtonStopCalculate, new Vector2(longText, 0)))
        {
            CancelSource.Cancel();
            Thread?.Join();
        }


        if (Processing)
        {
            Helper.TextColored(ImGuiColors.DalamudViolet, $"{Language.TermsProgress}:");
            using var indent = ImRaii.PushIndent(10.0f);

            if (IgnoreBuild || LevelingPool != null)
                Helper.WrappedError(Language.BuilderLevelingWarningSlow);
            Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingInfoAtRank}: {ProgressRank}");
            Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingInfoProgressFor}: {Progress} / {PossibleBuilds}");
            Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingInfoElapsedTotal}: {DateTime.Now - StartTime}");
            Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingInfoElapsedCurrent}: {DateTime.Now - ProgressStartTime}");
        }
        else if (LastLevelingOutcome == LevelingOutcome.Failed)
        {
            Helper.WrappedError(Language.BuilderLevelingErrorCalculationFailed);
        }
        else if (LastLevelingOutcome == LevelingOutcome.NoBuilds)
        {
            Helper.WrappedError(Language.BuilderLevelingErrorNoBuilds);
        }

        ImGuiHelpers.ScaledDummy(5.0f);

        width = avail / 3;
        Helper.TextColored(ImGuiColors.DalamudViolet, $"{Language.TermsOptions}:");
        using (ImRaii.PushIndent(10.0f))
        {
            ImGui.Checkbox(Language.BuilderLevelingCheckboxIgnoreBuild, ref IgnoreBuild);
            ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipIgnoreBuild);
            ImGui.Checkbox(Language.BuilderLevelingCheckboxIgnoreUnlocks, ref IgnoreUnlocks);
            ImGui.Checkbox(Language.BuilderLevelingCheckboxIgnoreShark, ref IgnoreShark);
            ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipIgnoreShark);
            ImGui.Checkbox(Language.BuilderLevelingCheckboxIgnoreUnmodified, ref IgnoreUnmodded);
            ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipIgnoreUnmodified);
            ImGui.Checkbox(Language.BuilderLevelingCheckboxAvgExp, ref AvgBonus);
            ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipAvgExp);
            if (ImGui.Checkbox($"{Language.BuilderCheckboxRestrictParts}##levelingPartPool", ref Plugin.Configuration.RestrictLevelingSolverParts))
                Plugin.Configuration.Save();
            ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipRestrictParts);

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Language.BuilderLevelingEntryObjective);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(width);
            using (var combo = ImRaii.Combo("##levelingObjectiveCombo", Plugin.Configuration.LevelingObjective.GetName()))
            {
                if (combo.Success)
                {
                    foreach (var objective in Enum.GetValues<LevelingObjective>())
                    {
                        if (ImGui.Selectable(objective.GetName(), objective == Plugin.Configuration.LevelingObjective))
                        {
                            Plugin.Configuration.LevelingObjective = objective;
                            Plugin.Configuration.Save();
                        }
                    }
                }
            }
            ImGuiComponents.HelpMarker(Language.BuilderLevelingTooltipObjective);
        }

        ImGui.AlignTextToFramePadding();
        Helper.TextColored(ImGuiColors.DalamudViolet, Language.BestEXPEntryDurationLimit);
        using (ImRaii.PushIndent(10.0f))
        {
            if (Plugin.Configuration.DurationLimit != DurationLimit.None)
                ImGui.Checkbox(Language.BestEXPCheckboxMaximizeDuration, ref Plugin.Configuration.MaximizeDuration);

            ImGui.SetNextItemWidth(width);
            using (var combo = ImRaii.Combo("##durationLimitCombo", Plugin.Configuration.DurationLimit.GetName()))
            {
                if (combo.Success)
                {
                    foreach (var durationLimit in Enum.GetValues<DurationLimit>())
                    {
                        if (ImGui.Selectable(durationLimit.GetName()))
                        {
                            Plugin.Configuration.DurationLimit = durationLimit;
                            Plugin.Configuration.Save();

                            OptionsChanged = true;
                        }
                    }
                }
            }

            if (Plugin.Configuration.DurationLimit == DurationLimit.Custom)
            {
                ImGui.SetNextItemWidth(width / 5f);
                if (ImGui.InputInt("##CustomHourInput", ref Plugin.Configuration.CustomHour, 0))
                {
                    Plugin.Configuration.CustomHour = Math.Clamp(Plugin.Configuration.CustomHour, 1, 123);
                    Plugin.Configuration.Save();
                }

                ImGui.SameLine();
                ImGui.TextUnformatted(":");
                ImGui.SameLine();
                ImGui.SetNextItemWidth(width / 5f);
                if (ImGui.InputInt("##CustomMinInput", ref Plugin.Configuration.CustomMinute, 0))
                {
                    Plugin.Configuration.CustomMinute = Math.Clamp(Plugin.Configuration.CustomMinute, 0, 59);
                    Plugin.Configuration.Save();
                }

                ImGui.SameLine();
                ImGui.TextUnformatted(Language.BestEXPEntryHoursandMinutes);
            }
        }

        Helper.TextColored(ImGuiColors.DalamudViolet, $"{Language.TermsAllowedSectors}: {AllowedSectors.Count}");
        using (ImRaii.PushIndent(10.0f))
        {
            if (AllowedChanged)
            {
                AllowedChanged = false;
                ExcelSheetSelector<SubmarineExploration>.FilteredSearchSheet = null!;
            }

            var listHeight = ImGui.GetTextLineHeight() * 6.5f; // 5 items max, we give padding space for 6.5
            using (ImRaii.PushFont(UiBuilder.IconFont))
                ImGui.Button(FontAwesomeIcon.Plus.ToIconString(), new Vector2(30.0f * ImGuiHelpers.GlobalScale, listHeight));

            if (ExcelSheetSelector<SubmarineExploration>.ExcelSheetPopup("LevelingAllowedSectorsAddPopup", out var row, LevelingAllowedPopupOptions))
            {
                var point = Sheets.ExplorationSheet.GetRow(row);
                if (!AllowedSectors.Contains(point.RowId))
                {
                    AllowedSectors.Add(point.RowId);
                    AllowedChanged = true;
                }
            }

            ImGui.SameLine();

            using (var listBox = ImRaii.ListBox("##AllowedSectors", new Vector2(-1, listHeight)))
            {
                if (listBox.Success)
                {
                    foreach (var s in AllowedSectors.ToArray().OrderBy(s => s))
                    {
                        var sector = Sheets.ExplorationSheet.GetRow(s);
                        if (ImGui.Selectable($"{MapToThreeLetter(sector.RowId, true)} - {NumToLetter(sector.RowId, true)}. {UpperCaseStr(sector.Destination)}"))
                        {
                            AllowedChanged = true;
                            AllowedSectors.Remove(sector.RowId);
                        }
                    }
                }
            }
        }

        ImGuiHelpers.ScaledDummy(5.0f);

        if (LastCalc.Count != 0)
        {
            var lastIdx = LastCalc.Last().Key;
            var modifier = new Box.Modifier
            {
                FPadding = new Vector4(7 * ImGuiHelpers.GlobalScale),
                FBorderColor = ImGui.GetColorU32(ImGui.ColorConvertFloat4ToU32(ImGuiColors.DalamudGrey))
            };

            Helper.TextColored(ImGuiColors.DalamudViolet, Language.BuilderLevelingResultLast);
            using (ImRaii.PushIndent(10.0f))
            {
                Box.SimpleBox(modifier, () =>
                {
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultStart} {LevelingStart.Rank} ({LevelingStart.Build})");
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultFinal} {LastCalc[lastIdx].RankReached} ({LastCalc[lastIdx].Build})");
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultVoyages} {lastIdx} ({GetStringFromTimespan(GetTimesFromJourneys(LastCalc.Values))})");
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultTotal} {LastCalc.Values.Sum(x => x.RouteExp):N0} ({Language.BuilderLevelingResultLeftover} {LastCalc[lastIdx].Leftover:N0})");
                });

                ImGui.SameLine(0, 30.0f * ImGuiHelpers.GlobalScale);

                Box.SimpleBox(modifier, () =>
                {
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultLimit} {LastOptions.Limit}");
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultMaximize} {LastOptions.MaximizeDurationLimit}");
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultObjective} {LastOptions.Objective.GetName()}");
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultAvg} {AvgBonus}");
                    ImGui.TextUnformatted($"{Language.BuilderLevelingResultUnlocks} {LastOptions.IgnoreUnlocks}");
                });
            }

            ImGuiHelpers.ScaledDummy(5.0f);

            if (ImGui.CollapsingHeader(Language.BuilderLevelingResultVoyageList, ImGuiTreeNodeFlags.Framed))
            {
                using var indent = ImRaii.PushIndent(10.0f);
                BoxList.RenderList(LastCalc, modifier, 1.0f, pair =>
                {
                    var (i, journey) = pair;
                    var (_, rankReached, leftover, routeExp, points, build) = journey;
                    Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingStepBuild} {build}");
                    Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingStepVoyage.Format(i)} {MapToThreeLetter(points[0], true)} {SectorsToPath(" -> ", points)}");
                    Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingStepGained} {routeExp:N0}");
                    if (LastOptions.Objective == LevelingObjective.ExpPerMinute)
                        Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingStepExpPerMinute} {journey.ExpPerMinute:N1}");
                    Helper.TextColored(ImGuiColors.HealerGreen, $"{Language.BuilderLevelingStepReached} {rankReached} - {GetRemaindExp(rankReached, leftover):P}%");
                });
            }
        }

        return true;
    }

    public float GetRemaindExp(int rank, uint exp)
    {
        return rank == Sheets.LastRank ? 0 : exp / (float) Sheets.RankSheet.GetRow((uint) rank).ExpToNext;
    }

    public TimeSpan GetTimesFromJourneys(IEnumerable<Journey> journeys) =>
        journeys.Select(t =>
        {
            var build = (Build.RouteBuild) t.Build;

            build.Rank = t.OldRank;
            return TimeSpan.FromSeconds(Voyage.CalculateDuration(Voyage.ToExplorationArray(t.Route), build.GetSubmarineBuild.Speed));
        }).Aggregate(TimeSpan.Zero, (current, timeSpan) => current + timeSpan);

    // 跑在自建執行緒上：未攔的例外＝遊戲結束，所以本體整段攔下，失敗留在分頁上（LevelingFailed）。
    public void DoThingsOffThread()
    {
        try
        {
            Processing = true;
            PossibleBuilds = 0;
            Progress = 1;

            var (outcome, outTree) = BuildRoute();
            if (outcome == LevelingOutcome.Success && CancelSource.IsCancellationRequested)
                outcome = LevelingOutcome.Cancelled;

            LastLevelingOutcome = outcome;
            if (outcome != LevelingOutcome.Success || outTree == null)
                return;

            LastCalc = outTree;

            // 結果框顯示這次計算實際生效的值：升級目標覆蓋時不是設定裡的 MaximizeDuration。
            LastOptions = (Plugin.Configuration.DurationLimit.GetName(), IgnoreBuild, IgnoreUnlocks, ObjectiveMaximizeDuration() ?? Plugin.Configuration.MaximizeDuration, LevelingRunObjective);
        }
        catch (Exception ex)
        {
            LastLevelingOutcome = LevelingOutcome.Failed;
            try
            {
                Plugin.Log.Error(ex, "Leveling calculation failed");
            }
            catch
            {
                // 記錄本身失敗（例如卸載途中）也不能讓例外穿出這條執行緒。
            }
        }
        finally
        {
            Processing = false;
        }
    }

    // 卸載時呼叫：取消計算並有上限地等它結束；計算在每個部件組合之間檢查取消。
    private void StopLevelingThread()
    {
        CancelSource.Cancel();
        if (Thread is { IsAlive: true } thread && !thread.Join(TimeSpan.FromSeconds(3)))
            Plugin.Log.Warning("SubmarineTracker：升級路線計算在 3 秒內沒有停下，卸載照常進行");
    }

    private (LevelingOutcome Outcome, Dictionary<int, Journey>? Tree) BuildRoute()
    {
        var routeBuilds = BuildParts();

        var count = 1;
        var outTree = new Dictionary<int, Journey>();
        var lastBuild = (Build: new Build.RouteBuild(), Voyages: 0);

        var unlocked = LevelingUnlocked;
        var allowed = LevelingAllowed;
        var hasAllowed = allowed.Length != 0;
        var mapBreaks = Sheets.ExplorationSheet
                              .Where(f => Sheets.ExplorationSheet.Where(t => t.StartingPoint).Select(t => t.RowId + 1).Contains(f.RowId))
                              .Where(r => (hasAllowed && allowed.Contains(r.RowId)) || IgnoreUnlocks || unlocked.Contains(r.RowId))
                              .ToDictionary(t => t.RankReq, t => (int)t.Map.RowId);

        ProgressRank = CurrentBuild.Rank;

        var lastMap = 0;
        var lastBuildRouteRank = 0;
        while (ProgressRank < TargetRank)
        {
            var (_, bestJourney) = outTree.LastOrDefault();
            var leftover = bestJourney?.Leftover ?? 0;
            var curBuild = lastBuild.Build;

            if (lastBuildRouteRank != ProgressRank)
            {
                lastBuildRouteRank = ProgressRank;
                var builds = routeBuilds.Where(t =>
                {
                    var build = t.GetSubmarineBuild.UpdateRank(ProgressRank);
                    return build.HighestRankPart() <= ProgressRank && build is { Speed: >= 20, Range: >= 20 };
                }).Select(t => new Build.RouteBuild(ProgressRank, t)).ToArray();

                var possibleMaps = mapBreaks.Where(t => t.Key <= ProgressRank).Select(t => t.Value - 1).Where(t => t >= lastMap).ToArray();

                Progress = 0;
                PossibleBuilds = builds.Length * possibleMaps.Length;

                bestJourney ??= new Journey(curBuild.Rank, ProgressRank, 0, 0, [0], curBuild.ToString());
                foreach (var build in builds)
                {
                    if (CancelSource.IsCancellationRequested)
                        return (LevelingOutcome.Cancelled, null);

                    var routeBuild = build;
                    var taskJourneys = new List<Task<Journey>>();

                    foreach (var possibleMap in possibleMaps)
                        taskJourneys.Add(Task.Run(() => GetJourney(routeBuild, possibleMap, unlocked, allowed)));

                    // ReSharper disable once CoVariantArrayConversion
                    try
                    {
                        Task.WaitAll(taskJourneys.ToArray(), CancelSource.Token);
                    }
                    catch (OperationCanceledException) when (CancelSource.IsCancellationRequested)
                    {
                        return (LevelingOutcome.Cancelled, null);
                    }
                    catch (Exception ex)
                    {
                        CancelSource.Cancel();
                        Plugin.Log.Error(ex, "Failed operation when waiting for tasks!");
                        return (LevelingOutcome.Failed, null);
                    }

                    if (CancelSource.IsCancellationRequested)
                        return (LevelingOutcome.Cancelled, null);

                    if (taskJourneys.Count == 0)
                    {
                        Plugin.Log.Error("No journeys returned, cancelling current build!");
                        return (LevelingOutcome.NoBuilds, null);
                    }

                    // we can still continue if this would be false, we also want to check if allowed list is set
                    var best = taskJourneys.Select(t => t.Result).OrderBy(LevelingScore).Last();
                    if (best.Route.Length != 0 && !hasAllowed)
                        lastMap = (int) Sheets.ExplorationSheet.GetRow(best.Route[0]).Map.RowId - 2;

                    if (LevelingScore(bestJourney) < LevelingScore(best) || (LevelingScore(bestJourney) == LevelingScore(best) && best.Build == lastBuild.Build.ToString()))
                    {
                        if ((!curBuild.SameBuildWithoutRank(routeBuild) && lastBuild.Voyages >= SwapAfter) || (routeBuild.SameBuildWithoutRank(CurrentBuild) && !IgnoreBuild) || outTree.Count == 0)
                        {
                            curBuild = routeBuild;
                            bestJourney = new Journey(routeBuild.Rank, ProgressRank, best.RouteExp, best.RouteExp, best.Route, routeBuild.ToString()) { ExpPerMinute = best.ExpPerMinute };
                        }
                        else if (curBuild.SameBuildWithoutRank(routeBuild))
                        {
                            bestJourney = new Journey(routeBuild.Rank, ProgressRank, best.RouteExp, best.RouteExp, best.Route, routeBuild.ToString()) { ExpPerMinute = best.ExpPerMinute };
                        }
                    }
                }
            }

            if (!lastBuild.Build.SameBuildWithoutRank(curBuild))
                lastBuild.Voyages = 0;

            lastBuild.Build = curBuild;
            lastBuild.Voyages++;

            if (CancelSource.IsCancellationRequested)
                return (LevelingOutcome.Cancelled, null);

            if (bestJourney!.RouteExp == 0)
            {
                Plugin.Log.Error("Journey returned 0 route exp!");
                return (LevelingOutcome.NoBuilds, null);
            }

            (ProgressRank, leftover) = Sectors.CalculateRankUp(ProgressRank, leftover + bestJourney.RouteExp);

            bestJourney = bestJourney with { RankReached = ProgressRank, Leftover = leftover };
            outTree.Add(count++, bestJourney);

            if (ProgressRank == 0 || CancelSource.IsCancellationRequested)
                break;
        }

        return CancelSource.IsCancellationRequested ? (LevelingOutcome.Cancelled, null) : (LevelingOutcome.Success, outTree);
    }

    private Journey GetJourney(Build.RouteBuild routeBuild, int possibleMap, uint[] unlocked, uint[] allowedSectors)
    {
        routeBuild.Map = possibleMap;

        var path = Voyage.FindBestRoute(routeBuild, unlocked, [], allowedSectors, IgnoreUnlocks, AvgBonus, ObjectiveMaximizeDuration());
        var exp = Sectors.CalculateExpForSectors(path.PathPretty, routeBuild.GetSubmarineBuild, AvgBonus);

        var expPerMinute = 0.0;
        if (LevelingRunObjective == LevelingObjective.ExpPerMinute)
        {
            var duration = Voyage.CalculateDuration(path.PathPretty, routeBuild.GetSubmarineBuild.Speed);
            expPerMinute = duration > 0 ? exp / (duration / 60.0) : 0.0;
        }

        Progress++;
        return new Journey(routeBuild.Rank, ProgressRank, exp, exp, path.Path, routeBuild.ToString()) { ExpPerMinute = expPerMinute };
    }

    // null＝照設定 MaximizeDuration（原本的算法）。
    private bool? ObjectiveMaximizeDuration() => LevelingRunObjective switch
    {
        LevelingObjective.ExpPerMinute => false,
        LevelingObjective.ExpPerVoyage => true,
        _ => null
    };

    // 「原本的算法」與「每趟經驗」都比單趟經驗；uint 轉 double 是精確的，比較結果與直接比 RouteExp 相同。
    private double LevelingScore(Journey journey)
        => LevelingRunObjective == LevelingObjective.ExpPerMinute ? journey.ExpPerMinute : journey.RouteExp;

    private List<Build.RouteBuild> BuildParts()
    {
        var routeBuilds = new List<Build.RouteBuild>();
        for (var hull = 0; hull < PartsCount; hull++)
        {
            for (var stern = 0; stern < PartsCount; stern++)
            {
                for (var bow = 0; bow < PartsCount; bow++)
                {
                    for (var bridge = 0; bridge < PartsCount; bridge++)
                    {
                        // 限制部件時，勾選的部件一開始就都能用，取代「鯊魚級／目前部件／非改級」的換裝規則。
                        if (!PartPool.Allows(LevelingPool, (hull * 4) + 3, (stern * 4) + 4, (bow * 4) + 1, (bridge * 4) + 2))
                            continue;

                        var build = new Build.RouteBuild(1, (hull * 4) + 3, (stern * 4) + 4, (bow * 4) + 1, (bridge * 4) + 2);
                        if (build.GetSubmarineBuild.HighestRankPart() < TargetRank && (LevelingPool != null || build.IsValidSubBuild(CurrentBuild, IgnoreShark, IgnoreUnmodded) || IgnoreBuild))
                            routeBuilds.Add(build);
                    }
                }
            }
        }

        return routeBuilds;
    }

    public record Journey(int OldRank, int RankReached, uint Leftover, uint RouteExp, uint[] Route, string Build)
    {
        // 只有升級目標是「每分鐘經驗」時才算，其餘為 0。
        public double ExpPerMinute { get; init; }
    }
}
