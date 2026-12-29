using System.Threading.Tasks;

namespace MonshouNoMusic.Core.Contracts.Platform;

/// <summary>
/// Estado del arranque y datos de «Copiar diagnóstico». Evita que las pantallas consulten el composition
/// root o las clases de una plataforma concreta.
/// </summary>
public interface IAppStatus
{
    /// <summary>
    /// Se completa cuando los ajustes están cargados y la base de datos abierta. <c>true</c> si la biblioteca
    /// está disponible.
    /// </summary>
    Task<bool> LibraryReady { get; }

    /// <summary>Motivo por el que la biblioteca no se pudo abrir (<c>null</c> si se abrió o aún no se intentó).</summary>
    string? LibraryError { get; }

    /// <summary>Estado de la salida de audio: reconexiones y paradas detectadas.</summary>
    string DescribeAudioOutput();

    /// <summary>Resultado de cargar la biblioteca nativa de SQLite, o <c>null</c> si la plataforma no lo necesita.</summary>
    string? DescribeNativeSqlite();
}
