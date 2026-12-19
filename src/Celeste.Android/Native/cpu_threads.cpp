// Splits the app's threads across CPU clusters without root:
//  - the SDL/game thread (where this is called) stays on the performance cores
//    (Cortex-A720 / Cortex-X4 on the Galaxy S24 FE);
//  - FMOD/audio/GC/binder helper threads are kept on the little Cortex-A520 cores.
// A tiny watcher thread re-applies the policy when FMOD creates new threads.
#include <android/log.h>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <dirent.h>
#include <sched.h>
#include <string>
#include <sys/syscall.h>
#include <thread>
#include <unistd.h>

#define LOG_TAG "CelesteCpu"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, LOG_TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, LOG_TAG, __VA_ARGS__)

namespace
{
	std::atomic<bool> g_started{false};
	std::atomic<bool> g_running{false};
	int g_gameTid = -1;
	cpu_set_t g_perfMask;
	cpu_set_t g_littleMask;
	cpu_set_t g_allMask;

	long ReadLong(const char* path)
	{
		FILE* f = fopen(path, "r");
		if (!f) return -1;
		char buf[64] = {};
		if (!fgets(buf, sizeof(buf), f))
		{
			fclose(f);
			return -1;
		}
		fclose(f);
		return atol(buf);
	}

	void DetectMasks()
	{
		CPU_ZERO(&g_allMask);
		CPU_ZERO(&g_perfMask);
		CPU_ZERO(&g_littleMask);

		long maxCpu = sysconf(_SC_NPROCESSORS_ONLN);
		if (maxCpu > CPU_SETSIZE) maxCpu = CPU_SETSIZE;
		if (maxCpu <= 0) maxCpu = 8;

		long caps[CPU_SETSIZE] = {};
		long minCap = -1, maxCap = -1;
		for (int i = 0; i < maxCpu; i++)
		{
			CPU_SET(i, &g_allMask);
			char path[128];
			snprintf(path, sizeof(path), "/sys/devices/system/cpu/cpu%d/cpu_capacity", i);
			long cap = ReadLong(path);
			if (cap <= 0)
			{
				// Fallback: max frequency as a capacity proxy.
				snprintf(path, sizeof(path), "/sys/devices/system/cpu/cpu%d/cpufreq/cpuinfo_max_freq", i);
				cap = ReadLong(path);
				if (cap <= 0) cap = 1;
			}
			caps[i] = cap;
			if (minCap < 0 || cap < minCap) minCap = cap;
			if (cap > maxCap) maxCap = cap;
		}
		// The little cluster is the slowest cluster; keep the cutoff close to it
		// so mid/big/prime cores all remain in the performance set.
		long cutoff = minCap + (maxCap - minCap) / 4;
		for (int i = 0; i < maxCpu; i++)
		{
			if (maxCap == minCap || caps[i] <= cutoff)
				CPU_SET(i, &g_littleMask);
			else
				CPU_SET(i, &g_perfMask);
		}
		if (CPU_COUNT(&g_littleMask) == 0 || CPU_COUNT(&g_perfMask) == 0)
		{
			// Unknown topology: do not pin.
			CPU_ZERO(&g_littleMask);
			CPU_ZERO(&g_perfMask);
			for (int i = 0; i < maxCpu; i++)
			{
				CPU_SET(i, &g_littleMask);
				CPU_SET(i, &g_perfMask);
			}
		}
	}

	bool IsAuxThread(const char* comm)
	{
		return strncmp(comm, "FMOD", 4) == 0
			|| strcmp(comm, "AudioTrack") == 0
			|| strncmp(comm, "SGen", 4) == 0
			|| strncmp(comm, "binder", 6) == 0
			|| strncmp(comm, "Finalizer", 9) == 0
			|| strncmp(comm, "ReferenceQueue", 14) == 0;
	}

	void ReadComm(int tid, char* out, size_t size)
	{
		char path[64];
		snprintf(path, sizeof(path), "/proc/self/task/%d/comm", tid);
		FILE* f = fopen(path, "r");
		if (!f)
		{
			out[0] = 0;
			return;
		}
		if (!fgets(out, size, f)) out[0] = 0;
		fclose(f);
		size_t len = strlen(out);
		while (len > 0 && (out[len - 1] == '\n' || out[len - 1] == '\r')) out[--len] = 0;
	}

	void Pin(int tid, const cpu_set_t& mask)
	{
		sched_setaffinity(tid, sizeof(cpu_set_t), &mask);
	}

	void WatcherLoop()
	{
		pid_t selfTid = syscall(SYS_gettid);
		Pin(selfTid, g_littleMask);
		while (g_running.load())
		{
			if (g_gameTid > 0)
				Pin(g_gameTid, g_perfMask);

			DIR* dir = opendir("/proc/self/task");
			if (dir)
			{
				struct dirent* entry;
				while ((entry = readdir(dir)) != nullptr)
				{
					if (entry->d_name[0] < '0' || entry->d_name[0] > '9')
						continue;
					int tid = atoi(entry->d_name);
					if (tid == g_gameTid || tid == selfTid)
						continue;
					char comm[32] = {};
					ReadComm(tid, comm, sizeof(comm));
					if (IsAuxThread(comm))
						Pin(tid, g_littleMask);
				}
				closedir(dir);
			}
			std::this_thread::sleep_for(std::chrono::milliseconds(750));
		}
	}

	std::string CpuList(const cpu_set_t& mask)
	{
		std::string out;
		for (int i = 0; i < CPU_SETSIZE; i++)
		{
			if (!CPU_ISSET(i, &mask)) continue;
			if (!out.empty()) out += ",";
			out += std::to_string(i);
		}
		return out;
	}
}

extern "C" __attribute__((visibility("default"))) void celeste_threads_start()
{
	bool expected = false;
	if (!g_started.compare_exchange_strong(expected, true))
		return;

	DetectMasks();
	g_gameTid = syscall(SYS_gettid);
	Pin(g_gameTid, g_perfMask);
	g_running.store(true);
	std::thread(WatcherLoop).detach();
	LOGI("thread split: game tid=%d perf=[%s] little=[%s]", g_gameTid,
		CpuList(g_perfMask).c_str(), CpuList(g_littleMask).c_str());
}
