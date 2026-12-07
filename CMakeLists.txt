cmake_minimum_required(VERSION 3.20)
project(PhoneUnlock LANGUAGES CXX)

if(NOT MSVC)
  message(FATAL_ERROR "MSVC (Visual Studio Build Tools) gerekli.")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
# LogonUI'nin VC++ runtime'a ihtiyac duymamasi icin statik CRT.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_compile_definitions(UNICODE _UNICODE NOMINMAX _WIN32_WINNT=0x0A00 NTDDI_VERSION=0x0A000000)
add_compile_options(/utf-8 /W4 /permissive- /EHsc)

set(WIN_LIBS secur32 credui advapi32 ole32 shlwapi uuid)

add_library(PhoneUnlockCP SHARED
  src/dll.cpp
  src/provider.cpp
  src/credential.cpp
  src/helpers.cpp
  src/PhoneUnlockCP.def)
target_link_libraries(PhoneUnlockCP PRIVATE ${WIN_LIBS})

add_executable(punlock tools/punlock.cpp src/helpers.cpp)
target_include_directories(punlock PRIVATE src)
target_link_libraries(punlock PRIVATE ${WIN_LIBS})
target_link_options(punlock PRIVATE "/MANIFESTUAC:level='requireAdministrator'")
