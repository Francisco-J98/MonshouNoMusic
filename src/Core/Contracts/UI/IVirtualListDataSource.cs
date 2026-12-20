namespace MonshouNoMusic.Core.Contracts.UI;

/// <summary>
/// Fuente de datos para la lista virtualizada. Solo se piden las filas visibles.
/// </summary>
/// <typeparam name="TRow">Tipo de la vista de fila reutilizable (nodo Godot en Fase 4).</typeparam>
public interface IVirtualListDataSource<in TRow> where TRow : class
{
    int Count { get; }

    /// <summary>Vincula los datos del índice a una fila reciclada. Zero-GC.</summary>
    void Bind(int index, TRow row);

    /// <summary>La fila sale de pantalla: liberar referencias (texturas, etc.).</summary>
    void Unbind(TRow row);
}

/// <summary>Contrato de una fila reciclable.</summary>
public interface IVirtualRow
{
    int BoundIndex { get; set; }

    bool IsSelected { get; set; }
}
