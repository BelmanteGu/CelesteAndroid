// Custom Vulkan loader for CelesteAndroid: lets the launcher choose an
// AdrenoTools driver package (RADV Xclipse on the Galaxy S24 FE) instead of
// Android's stock Vulkan driver. SDL loads this library through
// SDL_HINT_VULKAN_LIBRARY and asks it for vkGetInstanceProcAddr.
#include <adrenotools/driver.h>
#include <android/log.h>
#include <dlfcn.h>
#include <mutex>
#include <string>

#define LOG_TAG "CelesteVk"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, LOG_TAG, __VA_ARGS__)

namespace
{
	std::mutex g_lock;
	std::string g_driverDir;
	std::string g_driverLib;
	std::string g_hooksDir;

	void* g_handle;
	void* g_getProcAddr;

	using GetProcAddr = void* (*)(void*, const char*);

	void* OpenLoader()
	{
		if (!g_driverDir.empty() && !g_driverLib.empty() && !g_hooksDir.empty())
		{
			// O AdrenoTools monta o caminho do driver como customDriverDir + customDriverName:
			// a pasta precisa terminar em '/' (como nos apps que usam a biblioteca).
			std::string driverDirWithSlash = g_driverDir;
			if (driverDirWithSlash.back() != '/')
			{
				driverDirWithSlash.push_back('/');
			}
			void* custom = adrenotools_open_libvulkan(
				RTLD_NOW,
				ADRENOTOOLS_DRIVER_CUSTOM,
				nullptr,
				g_hooksDir.c_str(),
				driverDirWithSlash.c_str(),
				g_driverLib.c_str(),
				nullptr,
				nullptr);
			if (custom)
			{
				LOGI("using custom Vulkan driver %s/%s", g_driverDir.c_str(), g_driverLib.c_str());
				return custom;
			}
			LOGW("could not load custom Vulkan driver %s/%s; falling back to Android's driver",
				g_driverDir.c_str(), g_driverLib.c_str());
		}
		void* system = dlopen("libvulkan.so", RTLD_NOW | RTLD_LOCAL);
		if (!system)
		{
			LOGW("could not load libvulkan.so: %s", dlerror());
		}
		return system;
	}
}

extern "C" __attribute__((visibility("default"))) void celeste_vk_set_driver(
	const char* driverDir, const char* driverLib, const char* hooksDir)
{
	std::lock_guard<std::mutex> lock(g_lock);
	g_driverDir = driverDir ? driverDir : "";
	g_driverLib = driverLib ? driverLib : "";
	g_hooksDir = hooksDir ? hooksDir : "";
}

extern "C" __attribute__((visibility("default"))) void* vkGetInstanceProcAddr(void* instance, const char* name)
{
	GetProcAddr get = nullptr;
	{
		std::lock_guard<std::mutex> lock(g_lock);
		if (!g_getProcAddr)
		{
			g_handle = OpenLoader();
			if (g_handle)
			{
				g_getProcAddr = dlsym(g_handle, "vkGetInstanceProcAddr");
				if (!g_getProcAddr)
				{
					LOGW("libvulkan has no vkGetInstanceProcAddr: %s", dlerror());
				}
			}
		}
		get = reinterpret_cast<GetProcAddr>(g_getProcAddr);
	}
	return get ? get(instance, name) : nullptr;
}
