using Dalamud.Interface.Windowing;
using SubmarineTracker.Data;
using SubmarineTracker.Resources;

namespace SubmarineTracker.Windows.Builder;

public partial class BuilderWindow : Window, IDisposable
{
    private readonly Plugin Plugin;

    public Build.RouteBuild CurrentBuild = new();

    private Submarine CurrentSubmarine = new();
    private FreeCompany FakeFC = FreeCompany.CreateFakeFC();

    private string CurrentInput = "";

    public BuilderWindow(Plugin plugin) : base($"{Language.WindowNameBuilder}##SubmarineTracker")
    {

        Plugin = plugin;
        RespectCloseHotkey = !Plugin.Configuration.PreventEscapeClosing;

        InitializeLeveling();
    }

    public void Dispose()
    {
        StopLevelingThread();
    }

    public override void PreDraw()
    {
        SizeConstraints = UiScale.MinWindowSize(470, 750);
        base.PreDraw();
    }

    public override void Draw()
    {
        var infoTabOpen = false;
        var shipTabOpen = false;

        var buttonHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y + Helper.GetSeparatorPaddingHeight;
        using (var child = ImRaii.Child("SubContent", new Vector2(0, -buttonHeight)))
        {
            if (child.Success)
            {
                using var tabBar = ImRaii.TabBar("SubBuilderTab");
                if (tabBar.Success)
                {
                    BuildTab();

                    RouteTab();

                    ExpTab();

                    shipTabOpen |= ShipTab();

                    shipTabOpen |= LevelingTab();

                    shipTabOpen |= AvailablePartsTab();

                    shipTabOpen |= LootTab();

                    infoTabOpen |= InfoTab();
                }

                if (!infoTabOpen && !shipTabOpen)
                    BuildStats();
            }
        }

        ImGui.Separator();
        ImGui.Dummy(new Vector2(Helper.GetSeparatorPaddingHeight));

        using (var child = ImRaii.Child("BottomBar", Vector2.Zero, false))
        {
            if (child.Success)
            {
                if (!infoTabOpen)
                {
                    using (ImRaii.PushColor(ImGuiCol.Button, ImGuiColors.ParsedBlue))
                        if (ImGui.Button(Language.BuilderWindowButtonReset))
                            Reset();

                    ImGui.SameLine();

                    ImGui.Button(Language.BuilderWindowButtonSave);
                    SaveBuild();

                    ImGui.SameLine();

                    ImGui.Button(Language.BuilderWindowButtonLoad);
                    LoadBuild();
                }
                else
                {
                    using (ImRaii.PushColor(ImGuiCol.Button, ImGuiColors.ParsedBlue))
                        if (ImGui.Button(Language.TermJoinDiscord))
                            Dalamud.Utility.Util.OpenLink("https://discord.gg/overseascasuals");

                    if (ImGui.IsItemHovered())
                        Helper.Tooltip(Language.OverseasDiscordTooltip);

                    ImGui.SameLine();

                    using (ImRaii.PushColor(ImGuiCol.Button, ImGuiColors.DalamudOrange))
                        if (ImGui.Button(Language.TermWebsite))
                            Plugin.Website();

                    if (ImGui.IsItemHovered())
                        Helper.Tooltip(Language.WebsiteTooltip);
                }

                Helper.MainMenuIcon();
            }
        }
    }

    private bool SaveBuild()
    {
        ImGui.SetNextWindowSize(new Vector2(UiScale.Px(200), UiScale.Px(90)));
        using var context = ImRaii.ContextPopupItem("##savePopup", ImGuiPopupFlags.None);
        if (!context.Success)
            return false;

        using var child = ImRaii.Child("SavePopupChild", Vector2.Zero, false);
        if (!child.Success)
            return false;

        var ret = false;
        ImGui.Dummy(UiScale.Px(3.0f, 3.0f));
        ImGui.SetNextItemWidth(UiScale.Px(180));
        ImGui.InputTextWithHint("##SavePopupName", Language.TermsName, ref CurrentInput, 128, ImGuiInputTextFlags.AutoSelectAll);
        ImGui.Dummy(UiScale.Px(3.0f, 3.0f));

        if (ImGui.Button(Language.BuilderWindowButtonSaveBuild))
        {
            // make sure that original sub hasn't changed in the future
            CurrentBuild.OriginalSub = 0;
            // 航點清單要複製：跟 CurrentBuild 共用同一份的話，之後換地圖或點航點會改到已存的配置。
            var saved = CurrentBuild with { Sectors = [..CurrentBuild.Sectors] };
            if (Plugin.Configuration.SavedBuilds.TryAdd(CurrentInput, saved))
            {
                Plugin.Configuration.Save();
                ret = true;
            }
            else
            {
                if (ImGui.GetIO().KeyCtrl)
                {
                    Plugin.Configuration.SavedBuilds[CurrentInput] = saved;
                    Plugin.Configuration.Save();
                    ret = true;
                }
            }

            if (!ret)
                Plugin.ChatGui.PrintError(Utils.ErrorMessage(Language.BuilderWindowErrorSameName));
        }

        if (ImGui.IsItemHovered())
            Helper.Tooltip(Language.BuilderWindowTooltipOverwrite);


        // ImGui issue #273849, children keep popups from closing automatically
        if (ret)
            ImGui.CloseCurrentPopup();

        return ret;
    }

    private bool LoadBuild()
    {
        ImGui.SetNextWindowSize(new Vector2(0, UiScale.Px(250)));
        using var context = ImRaii.ContextPopupItem("##LoadPopup", ImGuiPopupFlags.None);
        if (!context.Success)
            return false;

        var longest = 0.0f;
        foreach (var (key, value) in Plugin.Configuration.SavedBuilds)
        {
            var width = ImGui.CalcTextSize(Utils.FormattedRouteBuild(key, value)).X;
            if (width > longest)
                longest = width;
        }

        // set width + padding
        ImGui.Dummy(new Vector2(longest + (UiScale.Px(30.0f)), 0));

        ImGui.Dummy(UiScale.Px(3.0f, 3.0f));
        Helper.TextColored(ImGuiColors.ParsedOrange, Language.BuilderWindowTipLoading);

        using var indent = ImRaii.PushIndent(5.0f);
        using var child = ImRaii.Child("LoadPopupChild", Vector2.Zero, false);
        if (!child.Success)
            return false;

        var ret = false;
        foreach (var (key, value) in Plugin.Configuration.SavedBuilds)
        {
            if (ImGui.Selectable(Utils.FormattedRouteBuild(key, value)))
            {
                CurrentBuild = value;
                if (CurrentBuild.Sectors.Count != 0)
                    CurrentBuild.UpdateOptimized(Voyage.FindCalculatedRoute(CurrentBuild.Sectors.ToArray()));
                else
                    CurrentBuild.NotOptimized();

                ret = true;
            }
        }

        // ImGui issue #273849, children keep popups from closing automatically
        if (ret)
            ImGui.CloseCurrentPopup();

        return ret;
    }

    public void Reset()
    {
        CurrentBuild = Build.RouteBuild.Empty;

        VoyageInterfaceSelection = 0;
        CacheValid = false;
    }
}
