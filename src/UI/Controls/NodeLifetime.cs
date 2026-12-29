using System;
using Godot;

namespace MonshouNoMusic.UI.Controls;

/// <summary>
/// Gestión del ciclo de vida de nodos creados como campos (<c>readonly … = new()</c>).
/// Un nodo que nunca llegó a añadirse al árbol (layout no usado, vista nunca mostrada,
/// panel desacoplado al cambiar de orientación) no lo libera su padre: hay que hacerlo
/// explícitamente en <c>NotificationPredelete</c> del propietario.
/// </summary>
public static class NodeLifetime
{
    /// <summary>Libera inmediatamente los nodos válidos que no tienen padre.</summary>
    public static void FreeDetached(params ReadOnlySpan<Node?> nodes)
    {
        foreach (Node? node in nodes)
        {
            if (node is not null && GodotObject.IsInstanceValid(node) && node.GetParent() is null)
            {
                node.Free();
            }
        }
    }
}
