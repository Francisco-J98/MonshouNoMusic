# Monshou No Music 1.1.5

Reproductor de música **100 % offline** para Android, Windows, Linux y macOS, hecho con Godot 4.8 .NET y C# 14
(.NET 10). Sin cuentas, sin anuncios y sin permiso de Internet.

| Biblioteca | Reproductor | Estadísticas | Tema Estelar |
|:---:|:---:|:---:|:---:|
| ![Biblioteca](docs/capturas/movil_biblioteca_canciones.png) | ![Reproductor](docs/capturas/movil_reproductor.png) | ![Estadísticas](docs/capturas/movil_estadisticas.png) | ![Tema Estelar](docs/capturas/movil_tema_estelar.png) |

![Escritorio](docs/capturas/escritorio_albumes.png)

Todas las capturas: [`docs/capturas/`](docs/capturas/README.md).

## Qué hace

- **Biblioteca** de más de 50 000 canciones con búsqueda instantánea, por canciones, álbumes, artistas, géneros,
  favoritas y carpetas. Memoria interna, tarjeta SD, USB y carpetas propias.
- **Sonido:** MP3, Ogg Vorbis, WAV y FLAC; reproducción sin pausas, fundido cruzado de 0 a 12 s, ecualizador de
  10 bandas, ReplayGain y visualizador de espectro.
- **Velocidad** de 0,5× a 2× con opción de mantener el tono. Las pistas de 10 minutos o más recuerdan por dónde ibas.
- **Temporizador de apagado:** de 5 minutos a 2 horas, o al terminar la canción.
- **Playlists** manuales, inteligentes (por reglas) e importación y exportación `.m3u8`.
- **Archivos:** editar etiquetas, carátula y letra `.lrc`; renombrar, mover y eliminar desde la app.
- **Estadísticas de escucha** por semana, mes, año o todo el historial.
- **Temas** AMOLED, Pizarra, Claro y Estelar, con acento a elegir o tomado de la carátula.
- **Android:** segundo plano, notificación y pantalla de bloqueo, auriculares y Bluetooth, modo coche y Android Auto.
- **Escritorio:** varios paneles, teclas multimedia, bandeja del sistema y arrastrar carpetas a la ventana.

Cómo se usa todo esto: [**Manual de usuario**](docs/MANUAL_USUARIO.md).

## Estado

| | |
|---|---|
| Versión | 1.1.5 (`versionCode 16`), 28 de diciembre de 2026. Historial en [`CHANGELOG.md`](CHANGELOG.md) |
| Pruebas automáticas | 712 unitarias, 5 pruebas dentro del motor y 23 benchmarks de memoria, todas correctas en la 1.1.5 (28 de diciembre de 2026, en Linux). También diferenciales, fuzzing, sanitizadores y mutación: [qué está demostrado y qué no](docs/PRUEBAS_AVANZADAS.md) |
| Sin probar | Android Auto en un coche o simulador, y los binarios de Windows y macOS. No se ha probado ninguna versión desde la 1.1.2 en un teléfono ni con Bluetooth real |
| Fallos conocidos | Pendiente de confirmar en el teléfono el arreglo de las paradas con salida externa: [Manual técnico §13](docs/MANUAL_TECNICO.md#13-paradas-con-salida-de-audio-externa-112). Los cinco de la 1.1.0 (entre ellos la vista **Letra**) están corregidos: [Manual técnico §12](docs/MANUAL_TECNICO.md#12-fallos-de-la-110-corregidos-en-la-111) |

## Instalar en Android

1. Copia `MonshouNoMusic-1.1.5.apk` al teléfono (Android 7 o superior, 64 bits) y ábrelo. Android pedirá permiso para
   instalar apps de ese origen.
2. Al abrir la app, concede **«Música y audio»** (en Android 12 y anteriores se llama «Almacenamiento»).
3. Si no aparece tu música: *Ajustes → Carpetas de música → Buscar música*.

Se instala encima de la 1.0.7 o posterior sin perder nada. Desde la 1.0.6 o anterior hay que desinstalar primero,
porque cambió la firma. Después de abrir la 1.1.0 o posterior **no se puede volver a la 1.0.9** sin borrar los datos de la app.

## Compilar

Requisitos: Godot **4.8 .NET** (`Godot_v4.8-stable_mono_*`) y .NET SDK 10.0.1xx. Para Android, además, SDK 36 y
JDK 17–21; para recompilar el plugin, NDK 29.0.14206865 y CMake 3.22.1.

```bash
dotnet build            # siempre antes de abrir o exportar en modo headless
godot --path .          # o abrir project.godot en el editor
godot --path . -- --mobile-preview=2   # ver la interfaz de móvil en el escritorio
```

### Pruebas

```bash
dotnet test tests/MonshouNoMusic.Tests -c Release                  # 712 pruebas
dotnet run -c Release --project tests/MonshouNoMusic.Benchmarks    # 23 hot-paths; sale con 1 si alguno asigna memoria

# Dentro del motor (código de salida 0 = OK). Usan la carpeta Música del usuario.
godot --headless --path . res://scenes/Diagnostics/AudioSmokeTest.tscn
godot --headless --path . res://scenes/Diagnostics/MetadataSmokeTest.tscn   # solo escribe en copias
godot --path . res://scenes/Diagnostics/UiSmokeTest.tscn                    # 33 comprobaciones
godot --path . res://scenes/Diagnostics/UiClickTest.tscn                    # 123 comprobaciones con clics y toques

# Salida de audio de Android contra un AAudio simulado (necesita ANDROID_NDK_HOME, JAVA_HOME y clang)
bash android-plugin/tests-native/run.sh
```

Pruebas diferenciales, fuzzing, ASan/UBSan y mutación: [`docs/PRUEBAS_AVANZADAS.md`](docs/PRUEBAS_AVANZADAS.md#8-cómo-repetirlo).

### Exportar

`export_presets.cfg` trae **Windows Desktop**, **Linux**, **macOS**, **Android APK** y **Android AAB**. Hacen falta las
plantillas `4.8.stable.mono`.

```bash
dotnet build -c ExportRelease && godot --headless --path . --import
godot --headless --path . --export-release "Linux" build/linux/MonshouNoMusic.x86_64
godot --headless --path . --install-android-build-template --export-release "Android APK" build/android/MonshouNoMusic.apk
```

Firma, keystore e integración continua: [Fase 5 §8–9](docs/FASE_5_PRODUCCION.md). El plugin de Android (Kotlin) está en
`android-plugin/` y ya viene compilado en `addons/MonshouNoMusicAndroid/bin/`.

## Documentación

| Documento | Para qué |
|---|---|
| [Manual de usuario](docs/MANUAL_USUARIO.md) | Usar la app, con capturas |
| [Manual técnico](docs/MANUAL_TECNICO.md) | Referencia para compilar, probar, publicar y ampliar |
| [Arquitectura por capas](docs/ARQUITECTURA_CAPAS.md) | Qué puede usar cada parte del código y dónde añadir lo nuevo |
| [Pruebas avanzadas](docs/PRUEBAS_AVANZADAS.md) | Qué se ha demostrado en ejecución real, qué no, y cómo repetirlo |
| [Cambios por versión](CHANGELOG.md) | Qué trajo cada versión |
| [Capturas](docs/capturas/README.md) | Índice de pantallas y cómo se hicieron |
| [Fase 1](docs/FASE_1_ARQUITECTURA.md) · [Fase 2](docs/FASE_2_AUDIO_Y_PLATFORM.md) · [Fase 3](docs/FASE_3_METADATOS_Y_PLAYLISTS.md) · [Fase 4](docs/FASE_4_UI_UX.md) · [Fase 5](docs/FASE_5_PRODUCCION.md) | Diseño detallado de cada subsistema |

## Estructura

| Carpeta | Contenido |
|---|---|
| [`src/Core`](src/Core/README.md), [`src/Utils`](src/Utils/README.md) | Dominio, contratos, primitivas sin asignaciones y utilidades. Proyectos propios, sin Godot |
| [`src/Storage`](src/Storage/README.md) | SQLite, escáner, archivos, playlists y ajustes. Proyecto propio, sin Godot |
| [`src/Metadata`](src/Metadata/README.md) | Etiquetas y letras. Proyecto propio, sin Godot |
| [`src/Audio`](src/Audio/README.md) | Motor, cola, decodificador FLAC, ecualizador y espectro |
| [`src/Platform`](src/Platform/README.md) | Android, escritorio y adaptadores de Godot |
| [`src/UI`](src/UI/README.md) | Interfaz |
| `src/App` | Arranque y composición de servicios (`AppBootstrap`) |
| `android-plugin/` | Plugin Kotlin: servicio en primer plano, notificación, Android Auto y MediaStore |
| `tests/` | Pruebas, benchmarks y archivos de muestra |
