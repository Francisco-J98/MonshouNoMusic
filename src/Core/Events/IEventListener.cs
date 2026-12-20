namespace MonshouNoMusic.Core.Events;

/// <summary>
/// Receptor de eventos tipados. Se usa una interfaz en lugar de delegados para que suscribirse y
/// publicar no generen closures ni asignaciones; los eventos son <c>struct</c> y se pasan por
/// referencia de solo lectura.
/// </summary>
/// <typeparam name="TEvent">Tipo valor del evento.</typeparam>
public interface IEventListener<TEvent> where TEvent : struct
{
    void OnEvent(in TEvent e);
}
