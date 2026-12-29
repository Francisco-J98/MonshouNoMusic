using MonshouNoMusic.Core.Contracts.Metadata;
using MonshouNoMusic.Core.Contracts.Storage;
using MonshouNoMusic.Core.Domain;
using MonshouNoMusic.Core.Results;
using MonshouNoMusic.Metadata.Reading;
using MonshouNoMusic.Metadata.Writing;
using MonshouNoMusic.Tests.Support;

namespace MonshouNoMusic.Tests.Metadata;

/// <summary>La canción nunca se pierde: qué pasa si la escritura miente, se corta o se queda sin permiso.</summary>
public class WriteSafetyTests
{
    private static readonly string Source = Fixtures.Get("TagMatrix", "v24_enc3.mp3");

    private static Track TrackAt(string path)
    {
        MetadataReadResult r = new BasicMetadataReader().Read(path, default).Value!;
        return TrackFactory.Make(1, path) with { Metadata = r.Metadata, Audio = r.Audio };
    }

    /// <summary>Lector que altera lo que se relee del temporal, como haría un escritor con un fallo.</summary>
    private sealed class LyingReader(Func<MetadataReadResult, MetadataReadResult> lie) : IMetadataReader
    {
        private readonly BasicMetadataReader _real = new();

        public bool CanRead(AudioFormat format) => _real.CanRead(format);

        public Result<MetadataReadResult> Read(string filePath, CancellationToken cancellationToken) => lie(_real.Read(filePath, cancellationToken).Value!);

        public Result<ArtworkData> ReadArtwork(string filePath, CancellationToken cancellationToken) => _real.ReadArtwork(filePath, cancellationToken);
    }

    public static TheoryData<string, bool> Lies() => new()
    {
        { "nada", true }, { "duración un poco distinta", true },
        { "formato", false }, { "duración", false }, { "título", false }, { "artista", false }, { "álbum", false }, { "artista del álbum", false },
        { "género", false }, { "año", false }, { "número", false }, { "sin carátula", false },
    };

    [Theory]
    [MemberData(nameof(Lies))]
    public async Task Verification_CatchesEveryWrongField(string lie, bool accepted)
    {
        using var dir = new TempDir();
        string path = dir.File("a.mp3");
        File.Copy(Source, path);
        byte[] original = File.ReadAllBytes(path);
        Track track = TrackAt(path);
        var reader = new LyingReader(r => lie switch
        {
            "formato" => r with { Audio = r.Audio with { Format = AudioFormat.Flac } },
            "duración" => r with { Audio = r.Audio with { Duration = r.Audio.Duration + TimeSpan.FromSeconds(5) } },
            "duración un poco distinta" => r with { Audio = r.Audio with { Duration = r.Audio.Duration + TimeSpan.FromMilliseconds(1) } },
            "título" => r with { Metadata = r.Metadata with { Title = "x" } },
            "artista" => r with { Metadata = r.Metadata with { Artist = "x" } },
            "álbum" => r with { Metadata = r.Metadata with { Album = "x" } },
            "artista del álbum" => r with { Metadata = r.Metadata with { AlbumArtist = "x" } },
            "género" => r with { Metadata = r.Metadata with { Genre = "x" } },
            "año" => r with { Metadata = r.Metadata with { Year = 1800 } },
            "número" => r with { Metadata = r.Metadata with { TrackNumber = 99 } },
            "sin carátula" => r with { HasEmbeddedArtwork = false },
            _ => r,
        });
        var writer = new TagFileRewriter(new DirectGateway(), reader, dir.Sub("cache"));
        byte[] cover = File.ReadAllBytes(Fixtures.Get("cover64.jpg"));
        Result<TagWriteOutcome> r = await writer.WriteAsync(track, new TagEdit(track.Metadata with { Comment = "nuevo" }, ArtworkEdit.Replace(cover, ArtworkMimeType.Jpeg, 64, 64)), default);
        Assert.Equal(accepted, r.IsSuccess);
        if (!accepted)
        {
            Assert.Equal(ErrorCode.MetadataWriteFailed, r.Error);
            Assert.Equal(original, File.ReadAllBytes(path));
        }

        Assert.Equal([path], Directory.GetFiles(dir.Path)); // sin temporales junto a la música
    }

    [Fact]
    public async Task Verification_CatchesArtworkThatSurvivesItsRemoval()
    {
        using var dir = new TempDir();
        string path = dir.File("a.mp3");
        File.Copy(Source, path);
        Track track = TrackAt(path);
        var writer = new TagFileRewriter(new DirectGateway(), new LyingReader(r => r with { HasEmbeddedArtwork = true }), dir.Sub("cache"));
        Assert.Equal(ErrorCode.MetadataWriteFailed, (await writer.WriteAsync(track, new TagEdit(track.Metadata, ArtworkEdit.Remove), default)).Error);
        Assert.Equal(File.ReadAllBytes(Source), File.ReadAllBytes(path));
    }

    private enum Failure
    {
        None,
        BeforeWriting,
        HalfWay,
        Cancelled,
    }

    /// <summary>ContentResolver de Android: puede fallar antes, a medias o al cancelar, y negar también la restauración.</summary>
    private sealed class FlakyGateway : IPlatformFileGateway
    {
        public Failure Mode { get; set; }

        public bool CanRestore { get; set; } = true;

        public int Notifications { get; private set; }

        public bool CanReplaceInPlace(in StorageLocation location) => false;

        public Task<Result> OverwriteContentAsync(StorageLocation location, string preparedFilePath, CancellationToken cancellationToken)
        {
            byte[] data = File.ReadAllBytes(preparedFilePath);
            bool restoring = preparedFilePath.EndsWith(".bak", StringComparison.Ordinal);
            if (restoring ? !CanRestore : Mode == Failure.BeforeWriting)
            {
                return Task.FromResult(Result.Fail(ErrorCode.AccessDenied, "consentimiento denegado"));
            }

            bool half = !restoring && Mode is Failure.HalfWay or Failure.Cancelled;
            File.WriteAllBytes(location.FilePath, half ? data[..(data.Length / 3)] : data);
            return restoring || Mode == Failure.None ? Task.FromResult(Result.Ok)
                : Mode == Failure.Cancelled ? Task.FromCanceled<Result>(new CancellationToken(true))
                : Task.FromResult(Result.Fail(ErrorCode.IoError, "sin espacio"));
        }

        public Task<Result> DeleteAsync(StorageLocation location, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<string>> RenameAsync(StorageLocation location, string newFileName, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Result<string>> MoveAsync(StorageLocation location, string destinationDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void NotifyMediaChanged(string oldPath, string? newPath) => Notifications++;
    }

    private static string[] Pending(TempDir dir) => Directory.Exists(dir.File("cache/tagwrite")) ? Directory.GetFiles(dir.File("cache/tagwrite")) : [];

    private static async Task<Result<TagWriteOutcome>> Edit(TempDir dir, FlakyGateway gateway, string path)
    {
        Track track = TrackAt(path);
        var writer = new TagFileRewriter(gateway, new BasicMetadataReader(), dir.File("cache"));
        return await writer.WriteAsync(track, new TagEdit(track.Metadata with { Title = "nuevo" }, ArtworkEdit.Keep), default);
    }

    [Fact]
    public async Task ScopedWrite_FailuresLeaveTheOriginal()
    {
        using var dir = new TempDir();
        string path = dir.File("a.mp3");
        File.Copy(Source, path);
        byte[] original = File.ReadAllBytes(path);
        var gateway = new FlakyGateway { Mode = Failure.BeforeWriting };
        Assert.Equal(ErrorCode.AccessDenied, (await Edit(dir, gateway, path)).Error);
        Assert.Equal(original, File.ReadAllBytes(path));

        gateway.Mode = Failure.HalfWay;
        Assert.Equal(ErrorCode.IoError, (await Edit(dir, gateway, path)).Error);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Pending(dir));
        Assert.Equal(0, gateway.Notifications);

        gateway.Mode = Failure.None;
        Assert.True((await Edit(dir, gateway, path)).IsSuccess);
        Assert.Equal("nuevo", TrackAt(path).Metadata.Title);
        Assert.Empty(Pending(dir));
        Assert.Equal(1, gateway.Notifications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScopedWrite_KeepsTheBackupUntilItCanBeRestored(bool cancelled)
    {
        using var dir = new TempDir();
        string path = dir.File("a.mp3");
        File.Copy(Source, path);
        byte[] original = File.ReadAllBytes(path);
        var gateway = new FlakyGateway { Mode = cancelled ? Failure.Cancelled : Failure.HalfWay, CanRestore = false };
        Assert.True((await Edit(dir, gateway, path)).IsFailure);
        Assert.NotEqual(original, File.ReadAllBytes(path));
        Assert.Equal([".bak", ".journal"], Pending(dir).Select(Path.GetExtension).Order());

        // Al arrancar sin permiso, la copia sigue ahí; con permiso, la canción vuelve entera.
        var writer = new TagFileRewriter(gateway, new BasicMetadataReader(), dir.File("cache"));
        Assert.Equal(0, await writer.RecoverInterruptedAsync(default));
        Assert.Equal(2, Pending(dir).Length);
        gateway.CanRestore = true;
        Assert.Equal(1, await writer.RecoverInterruptedAsync(default));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(Pending(dir));
        Assert.Equal(0, await writer.RecoverInterruptedAsync(default));
    }

    [Fact]
    public async Task Recovery_DiscardsUnreadableJournals()
    {
        using var dir = new TempDir();
        string scratch = dir.Sub("cache/tagwrite");
        File.WriteAllText(Path.Join(scratch, "a.journal"), "esto no es un diario");
        File.WriteAllText(Path.Join(scratch, "a.bak"), "x");
        var writer = new TagFileRewriter(new FlakyGateway(), new BasicMetadataReader(), dir.File("cache"));
        Assert.Equal(0, await writer.RecoverInterruptedAsync(default));
        Assert.Empty(Pending(dir));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        File.WriteAllText(Path.Join(scratch, "b.journal"), "x");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.RecoverInterruptedAsync(cancelled.Token));
    }
}
