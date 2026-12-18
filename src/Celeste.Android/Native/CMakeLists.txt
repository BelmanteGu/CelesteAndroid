# AdrenoTools-based Vulkan loader for custom drivers (for example RADV Xclipse).
# The .so files are copied into Native/prebuilt/arm64-v8a by scripts/build-vkloader-android.sh.
cmake_minimum_required(VERSION 3.22)
project(celeste_vkloader LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

set(ADRENOTOOLS "${CMAKE_CURRENT_SOURCE_DIR}/adrenotools")

add_library(linkernsbypass STATIC
	"${ADRENOTOOLS}/lib/linkernsbypass/android_linker_ns.cpp"
	"${ADRENOTOOLS}/lib/linkernsbypass/elf_soname_patcher.cpp"
)
target_include_directories(linkernsbypass PUBLIC "${ADRENOTOOLS}/lib/linkernsbypass")
target_compile_options(linkernsbypass PRIVATE -fPIC)

add_library(adrenotools STATIC
	"${ADRENOTOOLS}/src/driver.cpp"
)
target_include_directories(adrenotools PUBLIC "${ADRENOTOOLS}/include" PRIVATE "${ADRENOTOOLS}/src")
target_compile_options(adrenotools PRIVATE -fPIC -Wall -Wextra)
target_link_libraries(adrenotools PUBLIC linkernsbypass android)

add_library(hook_impl SHARED
	"${ADRENOTOOLS}/src/hook/hook_impl.cpp"
)
target_include_directories(hook_impl PRIVATE "${ADRENOTOOLS}/include" "${ADRENOTOOLS}/lib/linkernsbypass")
target_compile_options(hook_impl PRIVATE -fPIC -Wall -Wextra)
target_link_libraries(hook_impl PRIVATE linkernsbypass log)
set_target_properties(hook_impl PROPERTIES CXX_VISIBILITY_PRESET hidden)

add_library(main_hook SHARED
	"${ADRENOTOOLS}/src/hook/main_hook.c"
)
target_compile_options(main_hook PRIVATE -fPIC -Wall -Wextra)
target_link_options(main_hook PRIVATE -Wl,-z,global)
target_link_libraries(main_hook PRIVATE hook_impl)
set_target_properties(main_hook PROPERTIES CXX_VISIBILITY_PRESET hidden)

add_library(celeste_vk SHARED
	"${CMAKE_CURRENT_SOURCE_DIR}/vk_loader.cpp"
)
target_compile_options(celeste_vk PRIVATE -fPIC -Wall -Wextra)
target_link_libraries(celeste_vk PRIVATE adrenotools log dl)
set_target_properties(celeste_vk PROPERTIES CXX_VISIBILITY_PRESET hidden)

add_library(celeste_threads SHARED
	"${CMAKE_CURRENT_SOURCE_DIR}/cpu_threads.cpp"
)
target_compile_options(celeste_threads PRIVATE -fPIC -Wall -Wextra)
target_link_libraries(celeste_threads PRIVATE log)
set_target_properties(celeste_threads PROPERTIES CXX_VISIBILITY_PRESET hidden)
