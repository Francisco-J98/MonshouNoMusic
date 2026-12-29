import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import java.net.URI
import java.security.MessageDigest
import java.util.zip.ZipInputStream

plugins {
    id("com.android.library")
    id("org.jetbrains.kotlin.android")
}

val pluginName = "MonshouNoMusicAndroid"
val pluginPackageName = "com.monshounomusic.android"

// Versiones fijadas: deben coincidir con export_plugin.gd (_get_android_dependencies).
// Son las últimas compatibles con la toolchain de Godot 4.8 (compileSdk 36, AGP 8.13.2).
val godotVersion = "4.8.0.stable"
val androidxMediaVersion = "1.7.0"
val androidxCoreVersion = "1.17.0"
// Debe coincidir con la versión de SQLitePCLRaw que trae Microsoft.Data.Sqlite en MonshouNoMusic.csproj.
val sqlitePclRawVersion = "2.1.14"
// SHA-256 del .nupkg de esa versión: hay que actualizarlo a la vez que la versión.
val sqlitePclRawSha256 = "ca0abf7f28d6559c8cf7b767a70ef6ec2109cb9bdd93dfe6266c65d893788fdf"

// Destino de los AAR: la carpeta addons/ del proyecto Godot (dos niveles por encima de plugin/).
val godotAddonDir = rootProject.projectDir.resolve("../addons/$pluginName")

android {
    namespace = pluginPackageName
    compileSdk = 36
    ndkVersion = "29.0.14206865"

    buildFeatures {
        buildConfig = true
    }

    defaultConfig {
        minSdk = 24
        manifestPlaceholders["godotPluginName"] = pluginName
        manifestPlaceholders["godotPluginPackageName"] = pluginPackageName
        buildConfigField("String", "GODOT_PLUGIN_NAME", "\"$pluginName\"")
        consumerProguardFiles("consumer-rules.pro")
        ndk {
            // Las arquitecturas que exporta la app (export_presets.cfg).
            abiFilters += listOf("arm64-v8a", "x86_64")
        }
    }

    // Salida de audio que se reconecta sola al cambiar de dispositivo (libOpenSLES.so propia, ver audio_output.c).
    externalNativeBuild {
        cmake {
            path = file("src/main/cpp/CMakeLists.txt")
            version = "3.22.1"
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    lint {
        // androidx.core 1.18+ exige compileSdk 37 / AGP 9, y androidx.media 1.8 depreca MediaSessionCompat:
        // se fijan las últimas versiones compatibles con la toolchain de Godot 4.8 (compileSdk 36, AGP 8.13).
        disable += "GradleDependency"
    }

    sourceSets {
        getByName("main") {
            // libe_sqlite3.so extraída del paquete oficial SQLitePCLRaw (ver extractSqliteNatives).
            jniLibs.srcDir(layout.buildDirectory.dir("generated/sqliteJniLibs"))
        }
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
    }
}

dependencies {
    compileOnly("org.godotengine:godot:$godotVersion")
    implementation("androidx.media:media:$androidxMediaVersion")
    implementation("androidx.core:core:$androidxCoreVersion")
}

/**
 * Descarga SQLitePCLRaw.lib.e_sqlite3.android (NuGet oficial, misma versión que usa
 * Microsoft.Data.Sqlite) y extrae jni/<abi>/libe_sqlite3.so del AAR interno.
 * Así la BD funciona en Android sin compilar SQLite a mano.
 */
val extractSqliteNatives by tasks.registering {
    val outDir = layout.buildDirectory.dir("generated/sqliteJniLibs")
    val version = sqlitePclRawVersion
    val expectedSha256 = sqlitePclRawSha256
    inputs.property("version", version)
    outputs.dir(outDir)
    doLast {
        val target = outDir.get().asFile
        target.deleteRecursively()
        target.mkdirs()
        val url = URI("https://api.nuget.org/v3-flatcontainer/sqlitepclraw.lib.e_sqlite3.android/$version/sqlitepclraw.lib.e_sqlite3.android.$version.nupkg").toURL()
        val nupkg = url.openStream().use { it.readBytes() }
        val actualSha256 = MessageDigest.getInstance("SHA-256").digest(nupkg).joinToString("") { "%02x".format(it) }
        check(actualSha256 == expectedSha256) { "SHA-256 inesperado en SQLitePCLRaw $version: $actualSha256" }
        var extracted = 0
        ZipInputStream(nupkg.inputStream()).use { outer ->
            while (true) {
                val entry = outer.nextEntry ?: break
                if (!entry.name.endsWith(".aar")) continue
                val aarBytes = outer.readBytes()
                ZipInputStream(aarBytes.inputStream()).use { aar ->
                    while (true) {
                        val inner = aar.nextEntry ?: break
                        val name = inner.name
                        if (name.startsWith("jni/") && name.endsWith("libe_sqlite3.so")) {
                            val abi = name.removePrefix("jni/").substringBefore('/')
                            val dest = target.resolve("$abi/libe_sqlite3.so")
                            dest.parentFile.mkdirs()
                            dest.writeBytes(aar.readBytes())
                            extracted++
                        }
                    }
                }
            }
        }
        check(extracted > 0) { "libe_sqlite3.so not found in SQLitePCLRaw.lib.e_sqlite3.android $version" }
    }
}

tasks.named("preBuild").configure { dependsOn(extractSqliteNatives) }

val copyDebugAar by tasks.registering(Copy::class) {
    description = "Copia el AAR debug a addons/$pluginName/bin/debug"
    from(layout.buildDirectory.dir("outputs/aar"))
    include("plugin-debug.aar")
    rename { "$pluginName-debug.aar" }
    into(godotAddonDir.resolve("bin/debug"))
}

val copyReleaseAar by tasks.registering(Copy::class) {
    description = "Copia el AAR release a addons/$pluginName/bin/release"
    from(layout.buildDirectory.dir("outputs/aar"))
    include("plugin-release.aar")
    rename { "$pluginName-release.aar" }
    into(godotAddonDir.resolve("bin/release"))
}

afterEvaluate {
    tasks.named("assembleDebug").configure { finalizedBy(copyDebugAar) }
    tasks.named("assembleRelease").configure { finalizedBy(copyReleaseAar) }
}
