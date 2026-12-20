#!/usr/bin/env bash
# Builds the AdrenoTools Vulkan loader and its hook libraries for arm64-v8a.
# Requires the Android NDK r27+ and CMake + Ninja:
#   NDK=/path/to/android-ndk-r27c scripts/build-vkloader-android.sh
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
ndk="${ANDROID_NDK_HOME:-${ANDROID_NDK:-$HOME/Android/Sdk/ndk/27.3.13750724}}"
build="$root/build/vkloader-arm64"
out="$root/src/Celeste.Android/Native/prebuilt/arm64-v8a"
cmake -S "$root/src/Celeste.Android/Native" -B "$build" -G Ninja \
  -DCMAKE_TOOLCHAIN_FILE="$ndk/build/cmake/android.toolchain.cmake" \
  -DANDROID_ABI=arm64-v8a \
  -DANDROID_PLATFORM=android-26 \
  -DANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON \
  -DCMAKE_BUILD_TYPE=Release
cmake --build "$build" --parallel
mkdir -p "$out"
cp "$build/libceleste_vk.so" "$build/libhook_impl.so" "$build/libmain_hook.so" "$build/libceleste_threads.so" "$out/"
"$ndk/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-strip" --strip-unneeded "$out"/*.so
ls -l "$out"
