using MonshouNoMusic.Core.Domain;

namespace MonshouNoMusic.UI.Layout;

/// <summary>
/// Decide el <see cref="LayoutMode"/> a partir del tamaño lógico (dp) del viewport, la plataforma y la
/// preferencia del usuario. Puro y testeable.
/// <list type="bullet">
/// <item>Modo coche: siempre <see cref="LayoutMode.Car"/> (apaisado, controles gigantes).</item>
/// <item>Ventana ancha (≥ 900 dp y apaisada) o tablet apaisada (lado corto ≥ 600 dp): multipanel.</item>
/// <item>Apaisado estrecho (teléfono girado): <see cref="LayoutMode.Landscape"/> (carátula + controles).</item>
/// <item>Resto: <see cref="LayoutMode.Portrait"/> (navegación inferior + mini reproductor).</item>
/// </list>
/// </summary>
public static class LayoutResolver
{
    public const float MultiPanelMinWidthDp = 900f;
    public const float TabletMinShortSideDp = 600f;

    public static LayoutMode Resolve(bool isMobile, OrientationPreference preference, float widthDp, float heightDp)
    {
        if (preference == OrientationPreference.CarMode)
        {
            return LayoutMode.Car;
        }

        bool landscape = widthDp > heightDp * 1.05f;
        if (!landscape)
        {
            return LayoutMode.Portrait;
        }

        float shortSide = heightDp < widthDp ? heightDp : widthDp;
        if (widthDp >= MultiPanelMinWidthDp && (!isMobile || shortSide >= TabletMinShortSideDp))
        {
            return LayoutMode.DesktopMultiPanel;
        }

        return LayoutMode.Landscape;
    }
}
