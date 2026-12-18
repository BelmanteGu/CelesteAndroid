using System;
using System.Runtime.InteropServices;
using Android.Util;

namespace CelesteAndroid
{
	/// <summary>Reparte los hilos del proceso entre los clústeres de CPU (ver Native/cpu_threads.cpp).</summary>
	internal static class CpuThreads
	{
		private const string Library = "celeste_threads";

		[DllImport(Library, EntryPoint = "celeste_threads_start", CallingConvention = CallingConvention.Cdecl)]
		private static extern void StartNative();

		public static void Start()
		{
			try
			{
				StartNative();
			}
			catch (Exception e)
			{
				Log.Warn(GameActivity.LogTag, "Couldn't apply the CPU thread split: " + e.Message);
			}
		}
	}
}
