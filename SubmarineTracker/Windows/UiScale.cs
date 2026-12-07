using Dalamud.Interface.Windowing;

namespace SubmarineTracker.Windows;

/// <summary>出廠字級（16 px）下的設計像素換成目前字級的像素。</summary>
/// <remarks>GetFontSize() 已含全域縮放，不再乘 GlobalScale；只在繪製中（含 PreDraw／PreOpenCheck）呼叫。</remarks>
public static class UiScale
{
    // Dalamud 出廠字級；不用 UiBuilder.DefaultFontSizePx：那是使用者改過的字級，當分母會抵銷放大。
    private const float FactoryFontSizePx = 16f;

    public static float Px(float designPixels) => designPixels * ImGui.GetFontSize() / FactoryFontSizePx;

    public static Vector2 Px(float x, float y) => new(Px(x), Px(y));

    /// <summary>給 Dalamud Window 的 Size／SizeConstraints：Window 套用時會再乘 GlobalScale，先除掉。</summary>
    public static Vector2 WindowPx(float x, float y) => Px(x, y) / ImGuiHelpers.GlobalScale;

    /// <summary>最小尺寸依字級、最大尺寸不限（同原本的 float.MaxValue）。</summary>
    public static Window.WindowSizeConstraints MinWindowSize(float x, float y) => new()
    {
        MinimumSize = WindowPx(x, y),
        MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
    };
}
