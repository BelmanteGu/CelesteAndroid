using System;
using System.Runtime.InteropServices;

namespace CelesteAndroid
{
	/// <summary>Ponte com Native/vk_loader.cpp (driver Vulkan personalizado via AdrenoTools).</summary>
	internal static class VulkanLoader
	{
		private const string Library = "celeste_vk";

		[DllImport(Library, EntryPoint = "celeste_vk_set_driver", CallingConvention = CallingConvention.Cdecl)]
		private static extern void CelesteVkSetDriver(
			[MarshalAs(UnmanagedType.LPUTF8Str)] string driverDir,
			[MarshalAs(UnmanagedType.LPUTF8Str)] string driverLib,
			[MarshalAs(UnmanagedType.LPUTF8Str)] string hooksDir);

		public static void Configure(string driverDir, string driverLib, string hooksDir) =>
			CelesteVkSetDriver(driverDir, driverLib, hooksDir);
	}
}
