using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// En pantallas táctiles Godot emula el ratón desde el dedo, pero al levantarlo el «puntero» se queda
/// donde estaba: el último botón tocado seguía pintado en estado <c>hover</c> («se queda como por encima»).
/// Tras soltar el último dedo se envía al viewport un movimiento de ratón fuera de la ventana, que limpia el
/// hover igual que cuando el ratón sale. Solo actúa con eventos táctiles reales (no en escritorio).
/// </summary>
[GlobalClass]
public sealed partial class TouchHoverReset : Node
{
    private static readonly StringName ClearMethod = "ClearHover";

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventScreenTouch { Pressed: false, Index: 0 })
        {
            // Diferido: primero el GUI procesa la liberación (el clic del botón), después se quita el hover.
            CallDeferred(ClearMethod);
        }
    }

    private void ClearHover()
    {
        Viewport? viewport = GetViewport();
        if (viewport is null || Input.IsMouseButtonPressed(MouseButton.Left))
        {
            return;
        }

        var away = new Vector2(-100000f, -100000f);
        viewport.PushInput(new InputEventMouseMotion { Position = away, GlobalPosition = away, Device = (int)InputEvent.DeviceIdEmulation });
    }
}
