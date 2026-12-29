cmake_minimum_required(VERSION 3.22.1)
project(MonshouNoMusicAudio C)

# Sustituto de libOpenSLES.so para el driver de audio de Godot. El nombre es deliberado: libgodot_android.so
# declara «NEEDED libOpenSLES.so» y así recibe esta biblioteca en lugar de la del sistema (ver audio_output.c).
add_library(OpenSLES SHARED audio_output.c)
target_compile_features(OpenSLES PRIVATE c_std_11)
target_compile_options(OpenSLES PRIVATE -Wall -Wextra -Werror -fvisibility=hidden)
target_link_options(OpenSLES PRIVATE -Wl,-z,max-page-size=16384 -Wl,--no-undefined)
target_link_libraries(OpenSLES PRIVATE log dl)
