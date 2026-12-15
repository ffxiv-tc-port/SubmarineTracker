using Dalamud.Interface.Windowing;
using SubmarineTracker.Resources;

namespace SubmarineTracker.Windows.Helpy;

public partial class HelpyWindow : Window, IDisposable
{
    private readonly Plugin Plugin;

    public HelpyWindow(Plugin plugin) : base($"{Language.WindowNameHelpy}##SubmarineTracker")
    {

        Plugin = plugin;
        RespectCloseHotkey = !Plugin.Configuration.PreventEscapeClosing;

        InitProgression();
    }

    public void Dispose() { }

    public override void PreDraw()
    {
        SizeConstraints = UiScale.MinWindowSize(720, 520);
        base.PreDraw();
    }

    public override void Draw()
    {
        var bottomContentHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y + Helper.GetSeparatorPaddingHeight;
        using (var contentChild = ImRaii.Child("HelpyContent", new Vector2(0, -bottomContentHeight)))
        {
            if (contentChild.Success)
            {
                using var tabBar = ImRaii.TabBar("##HelperTabBar");
                if (tabBar.Success)
                {
                    ProgressionTab();

                    StorageTab();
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

