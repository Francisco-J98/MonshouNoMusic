# Arquitectura por capas

Cómo se separa el código de Monshou No Music, qué lo garantiza y dónde poner cada cosa nueva. Vigente desde la 1.1.4.

## 1. Resumen

El núcleo no depende de Godot, y ahora lo impide el compilador. Hasta la 1.1.3 todo se compilaba en un único proyecto y la
separación era solo por carpetas: un `using Godot;` en `Core` habría compilado en la app sin avisar.

| Proyecto | Carpeta | Puede usar | SDK |
|---|---|---|---|
| `MonshouNoMusic.Core` | `src/Core` | Nada: ni proyectos ni paquetes | `Microsoft.NET.Sdk` |
| `MonshouNoMusic.Utils` | `src/Utils` | Core | `Microsoft.NET.Sdk` |
| `MonshouNoMusic.Storage` | `src/Storage` | Core, Utils y `Microsoft.Data.Sqlite` | `Microsoft.NET.Sdk` |
| `MonshouNoMusic.Metadata` | `src/Metadata` | Core y Utils | `Microsoft.NET.Sdk` |
| `MonshouNoMusic` (la app) | `src/Audio`, `src/Platform`, `src/UI`, `src/App` | Todo lo anterior y Godot | `Godot.NET.Sdk/4.8.0` |

```
MonshouNoMusic (Godot): App · UI · Audio · Platform
      │            │             │
      ▼            ▼             │
   Storage      Metadata         │
      │            │             │
      └──► Utils ◄─┴─────────────┤
             │                   │
             ▼                   │
           Core ◄────────────────┘
```

Las flechas son las únicas dependencias posibles. Storage y Metadata no se conocen entre sí: se comunican con los
contratos y eventos de Core.

## 2. Dentro del proyecto Godot

Audio, Platform y UI comparten proyecto porque dependen del motor. Ahí el compilador no separa, así que lo vigilan las
pruebas (`LayerTests`):

| Capa | No puede usar |
|---|---|
| `UI` | Audio, Metadata, Storage, Platform ni App |
| `Audio` | UI, Metadata, Storage, Platform ni App |
| `Platform` | UI, Audio, Storage ni App. Sí Metadata: sus clases de carátulas usan los lectores de imagen |
| `App` | Sin límite: es el único sitio que conoce todas las clases concretas y las conecta |

Dos excepciones, ambas a propósito:

- `UI/Shell/MainShell.cs` lee `AppBootstrap` para obtener el registro de servicios. Es el punto donde la escena principal
  se engancha al arranque.
- `UI/Diagnostics/` son pruebas que corren dentro del motor.

## 3. Cómo hablan las pantallas con el resto

Una pantalla pide un contrato de Core a `UiContext` y nunca crea ni nombra la clase que hay detrás.

| La pantalla usa | La implementa | Antes de la 1.1.4 |
|---|---|---|
| `IPlaybackController` | `Audio/Engine/PlaybackController` | La clase concreta, en `UiContext` y `PlaybackExtras` |
| `IArtworkEditorFactory<ImageTexture>` → `IArtworkEditor<ImageTexture>` | `Platform/GodotEngine/Artwork/ArtworkEditor` | `new ArtworkEditor()` en `MetadataEditorView` |
| `ILyricsProvider.Parse` y `Serialize` | `Metadata/Lyrics/LrcLyricsProvider` | `LrcFormat` en `LyricsView` |
| `IArtworkCache<ImageTexture>.ClearDisk` | `Platform/GodotEngine/Artwork/ArtworkTextureCache` | Conversión a la clase concreta en `SettingsView` |
| `EqualizerPresets` (datos en `Core/Domain`) | — | `GodotEqualizer.BuiltInPreset` en `EqualizerView` |
| `IAppStatus` | `App/AppStatus` | `AppBootstrap` y `AndroidSqliteBootstrap` en `SettingsView` |

Cuando un contrato necesita un tipo del motor se hace genérico (`IArtworkCache<TTexture>`, `IArtworkEditor<TTexture>`), y
Core sigue sin conocer `ImageTexture`.

`AppStatus` es una clase aparte y no el propio `AppBootstrap`: `ServiceRegistry` libera al cerrar todo servicio
`IDisposable`, y un nodo de Godot lo es.

## 4. Qué lo garantiza

| Si alguien… | Lo detecta |
|---|---|
| usa Godot en Core, Utils, Storage o Metadata | El compilador: error CS0246 |
| usa Storage desde Core, o SQLite fuera de Storage en esas capas | El compilador |
| añade una referencia de proyecto o paquete que no toca | `LayerTests`: compara cada `.csproj` y cada ensamblado con la tabla de §1 |
| usa una clase de Audio, Metadata, Storage o Platform en una pantalla | `LayerTests`: revisa el código de `src/UI`, `src/Audio` y `src/Platform` |

`LayerTests` está en `tests/MonshouNoMusic.Tests/Architecture/` y corre con el resto de pruebas, también en la
integración continua. Se comprobó rompiendo las reglas a propósito: un `using Godot;` en Core no compila, y tanto
`GodotSharp` en Utils como una clase de Audio en una pantalla hacen fallar las pruebas.

La revisión de `src/UI`, `src/Audio` y `src/Platform` es de texto: busca los espacios de nombres en el código. Detecta el
uso normal, no un rodeo deliberado.

## 5. Compilación

- **Nada cambia al compilar.** `dotnet build`, el editor de Godot y la exportación compilan los cinco proyectos solos.
- **Ajustes comunes** (C# 14, nullable, analizadores) de las capas: `src/Directory.Build.props`.
- **`bin/` y `obj/`** de las capas van a `.godot/mono/temp/capas/`. Dentro de `src/`, Godot los tomaría por recursos y
  acabarían en la app exportada.
- **Configuraciones.** Las capas definen también `ExportDebug` y `ExportRelease`, que Godot usa al exportar y que
  `Microsoft.NET.Sdk` no conoce.
- **SQLite en Android.** El paquete está en Storage, pero la regla que quita la `libe_sqlite3.so` de Linux sigue en
  `MonshouNoMusic.csproj`, que es el proyecto que se publica. En el APK de la 1.1.4 la biblioteca es idéntica a la de
  la 1.1.3.
- **Tipos `internal`.** Cada capa los abre solo a las pruebas y los benchmarks. La app no los ve.

### Pruebas

Las pruebas y los benchmarks referencian los cuatro proyectos: prueban los mismos ensamblados que usa la app. De Audio,
Platform y UI siguen compilando por separado los ficheros sin Godot (decodificador FLAC, cola, controlador, matemática de
la interfaz), listados en `tests/SharedSources.props`, porque el proyecto Godot no se puede cargar sin el motor.

## 6. Dónde va lo nuevo

| Quiero añadir… | Va en |
|---|---|
| Un dato, evento o contrato | `src/Core` |
| Algo que consulta la base de datos o toca archivos de música | `src/Storage` |
| Un lector o escritor de etiquetas | `src/Metadata` |
| Algo que necesita `Image`, `Node` u otra clase del motor y no es una pantalla | `src/Platform/GodotEngine` o `src/Audio` |
| Una pantalla | `src/UI`. Si necesita algo de otra capa: contrato en Core, implementación en su capa, registro en `AppBootstrap` y propiedad en `UiContext` |

Una capa nueva sin Godot: carpeta en `src/` con su `.csproj` de `Microsoft.NET.Sdk`; después, `ProjectReference` y
`Compile Remove` en `MonshouNoMusic.csproj`, la solución, `tests/SharedSources.props` y una fila en `LayerTests`.

## 7. Lo que no se ha separado

El decodificador FLAC, la cola y el controlador no usan Godot, pero siguen en el proyecto de la app junto al motor de
audio. Las pruebas los compilan sin Godot, así que un uso accidental también se detecta, aunque más tarde. Separarlos
sería el siguiente paso natural si el audio crece.
