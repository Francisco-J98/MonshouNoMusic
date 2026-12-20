namespace MonshouNoMusic.Core.Primitives;

/// <summary>
/// Contrato opcional para objetos gestionados por <see cref="ObjectPool{T}"/> o
/// <see cref="ConcurrentObjectPool{T}"/>: permite restablecer estado sin asignaciones.
/// </summary>
public interface IPoolable
{
    /// <summary>Invocado justo después de sacar el objeto del pool.</summary>
    void OnRent();

    /// <summary>Invocado justo antes de devolver el objeto al pool. Debe liberar referencias.</summary>
    void OnReturn();
}
