using System.Globalization;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using SubmarineTracker.Resources;

namespace SubmarineTracker.Windows.Loot;

public partial class LootWindow : Window, IDisposable
{
    private readonly Plugin Plugin;

    private string Format = string.Empty;
    private static readonly Vector2 IconSize = new(28, 28);

    public LootWindow(Plugin plugin) : base($"{Language.WindowTitleCustomLoot}##SubmarineTracker")
    {

        Plugin = plugin;
        RespectCloseHotkey = !Plugin.Configuration.PreventEscapeClosing;

        InitializeAnalyse();
    }

    public void Dispose() { }

    public override void PreDraw()
    {
        SizeConstraints = UiScale.MinWindowSize(370, 600);
        base.PreDraw();
    }

    public override void Draw()
    {
        Format = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;

        var bottomContentHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y + Helper.GetSeparatorPaddingHeight;
        using (var contentChild = ImRaii.Child("SubContent", new Vector2(0, -bottomContentHeight)))
        {
            if (contentChild.Success)
            {
                using var tabBar = ImRaii.TabBar("##LootTabBar");
                if (tabBar.Success)
                {
                    CustomLootTab();

                    VoyageTab();

                    RouteTab();

                    AnalyseTab();

                    ExportTab();
                }
            }
        }

        ImGui.Separator();
        ImGui.Dummy(new Vector2(Helper.GetSeparatorPaddingHeight));

        using var bottomChild = ImRaii.Child("BottomBar", Vector2.Zero, false, 0);
        if (!bottomChild.Success)
            return;

        Helper.MainMenuIcon();
    }
}
