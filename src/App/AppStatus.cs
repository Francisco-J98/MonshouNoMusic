using System.Threading.Tasks;
using MonshouNoMusic.Core.Contracts.Platform;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Platform.Android;

namespace MonshouNoMusic.App;

/// <summary>
/// <see cref="IAppStatus"/> sobre <see cref="AppBootstrap"/>. Es una clase aparte porque el registro de
/// servicios libera al cerrar todo lo que sea <c>IDisposable</c>, y un nodo de Godot lo es.
/// </summary>
internal sealed class AppStatus(AppBootstrap app) : IAppStatus
{
    public Task<bool> LibraryReady => app.LibraryReady;

    public string? LibraryError => app.LibraryError;

    public string DescribeAudioOutput() => app.DescribeAudioOutput();

    public string? DescribeNativeSqlite() =>
        app.Platform.Kind == PlatformKind.Android ? AndroidSqliteBootstrap.Report : null;
}
