using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Android.Content;
using Android.OS;
using Android.Util;
using Microsoft.Win32.SafeHandles;
using Path = System.IO.Path;
using Uri = Android.Net.Uri;

namespace CelesteAndroid
{
	/// <summary>Pacote de driver Vulkan importado pelo usuário (formato AdrenoTools).</summary>
	public sealed record VulkanDriver(string Name, string Library, string Version, string Directory);

	/// <summary>
	/// Guarda o driver Vulkan personalizado (ex.: RADV Xclipse para o Galaxy S24 FE / Exynos 2400e).
	/// O pacote é o mesmo .zip que Winlator e Eden usam: um meta.json e o .so do driver na raiz.
	/// O carregamento em si fica no Native/vk_loader.cpp, que usa o AdrenoTools.
	/// </summary>
	public static class DriverStore
	{
		private const string DriverDirName = "drivers";
		private const string MetaName = "meta.json";
		private const int MetaBytes = 64 << 10;
		private const int MaxDriverFiles = 32;
		private const long MaxDriverBytes = 256L << 20;

		private static readonly Regex SafeLibraryName = new(
			@"^[A-Za-z0-9_][A-Za-z0-9._+@-]{0,100}\.so$",
			RegexOptions.CultureInvariant);

		public static string DirectoryPath(Context context) =>
			Path.Combine(context.FilesDir!.AbsolutePath, DriverDirName);

		/// <summary>O driver importado no momento, ou nulo se não houver (ou se o arquivo sumiu).</summary>
		public static VulkanDriver? Current(Context context)
		{
			string library = LauncherPrefs.CustomDriverLibrary(context);
			if (!SafeLibraryName.IsMatch(library))
			{
				return null;
			}
			string directory = DirectoryPath(context);
			if (!File.Exists(Path.Combine(directory, library)))
			{
				return null;
			}
			string name = LauncherPrefs.CustomDriverName(context);
			string version = LauncherPrefs.CustomDriverVersion(context);
			return new VulkanDriver(string.IsNullOrWhiteSpace(name) ? library : name, library, version, directory);
		}

		/// <summary>Importa o .zip de um driver AdrenoTools e o seleciona para o jogo.</summary>
		public static VulkanDriver Import(Context context, Uri zipUri)
		{
			ContentResolver resolver = context.ContentResolver!;
			using ParcelFileDescriptor pfd = resolver.OpenFileDescriptor(zipUri, "r")
				?? throw new InstallException("Couldn't open the driver package.");
			using var stream = new FileStream(new SafeFileHandle(pfd.DetachFd(), ownsHandle: true), FileAccess.Read);
			using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

			ZipArchiveEntry? metaEntry = null;
			foreach (ZipArchiveEntry entry in zip.Entries)
			{
				if (entry.Name == MetaName && entry.FullName == MetaName)
				{
					metaEntry = entry;
					break;
				}
			}
			if (metaEntry == null)
			{
				throw new InstallException("That .zip isn't a Vulkan driver package (meta.json is missing).");
			}

			using (Stream metaStream = metaEntry.Open())
			{
				using var metaBuffer = new MemoryStream();
				byte[] buffer = new byte[4096];
				int count;
				while ((count = metaStream.Read(buffer, 0, buffer.Length)) > 0)
				{
					if (metaBuffer.Length + count > MetaBytes)
					{
						throw new InstallException("The driver's meta.json is too big.");
					}
					metaBuffer.Write(buffer, 0, count);
				}
				metaBuffer.Position = 0;
				string? name;
				string? library;
				string? version;
				int minApi;
				using (JsonDocument meta = JsonDocument.Parse(metaBuffer))
				{
					JsonElement root = meta.RootElement;
					if (root.ValueKind != JsonValueKind.Object)
					{
						throw new InstallException("The driver's meta.json is not valid.");
					}
					if (Number(root, "schemaVersion") != 1)
					{
						throw new InstallException("That driver package uses an unknown format.");
					}
					library = Text(root, "libraryName");
					name = Text(root, "name");
					version = Text(root, "driverVersion");
					minApi = (int)(Number(root, "minApi") ?? 0);
				}
				if (string.IsNullOrEmpty(library) || !SafeLibraryName.IsMatch(library))
				{
					throw new InstallException("The driver package doesn't name a valid Vulkan library.");
				}
				if (minApi > (int)Build.VERSION.SdkInt)
				{
					throw new InstallException($"That driver needs Android API {minApi}; this device has API {(int)Build.VERSION.SdkInt}.");
				}

				string directory = DirectoryPath(context);
				string staging = directory + ".importing";
				TryDeleteDirectory(staging);
				System.IO.Directory.CreateDirectory(staging);
				try
				{
					int files = 0;
					long total = 0;
					bool hasLibrary = false;
					byte[] copyBuffer = new byte[64 << 10];
					foreach (ZipArchiveEntry entry in zip.Entries)
					{
						if (entry.Name.Length == 0)
						{
							continue;
						}
						if (entry.FullName != entry.Name)
						{
							if (entry.Name.EndsWith(".so", StringComparison.OrdinalIgnoreCase) || entry.Name == MetaName)
							{
								throw new InstallException("The driver package keeps its library inside a folder.");
							}
							continue;
						}
						if (entry.Name == MetaName || !entry.Name.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
						{
							continue;
						}
						if (!SafeLibraryName.IsMatch(entry.Name) || ++files > MaxDriverFiles)
						{
							throw new InstallException("The driver package has an invalid or excessive library file.");
						}
						string destination = Path.Combine(staging, entry.Name);
						using (Stream input = entry.Open())
						using (FileStream output = File.Create(destination))
						{
							int read;
							while ((read = input.Read(copyBuffer, 0, copyBuffer.Length)) > 0)
							{
								total += read;
								if (total > MaxDriverBytes)
								{
									throw new InstallException("The driver package is too big.");
								}
								output.Write(copyBuffer, 0, read);
							}
						}
						if (!IsArm64Elf(destination))
						{
							throw new InstallException($"{entry.Name} isn't a 64-bit ARM library.");
						}
						hasLibrary |= entry.Name == library;
					}
					if (!hasLibrary)
					{
						throw new InstallException($"The driver package doesn't contain {library}.");
					}

					string parent = Path.GetDirectoryName(directory)!;
					System.IO.Directory.CreateDirectory(parent);
					TryDeleteDirectory(directory);
					System.IO.Directory.Move(staging, directory);
					string displayName = Clean(name);
					if (displayName.Length == 0)
					{
						displayName = library;
					}
					string displayVersion = Clean(version);
					LauncherPrefs.SetCustomDriver(context, displayName, library, displayVersion);
					LauncherPrefs.SetUseOpenGL(context, false);
					LauncherPrefs.SetCustomDriverEnabled(context, true);
					return new VulkanDriver(displayName, library, displayVersion, directory);
				}
				catch
				{
					TryDeleteDirectory(staging);
					throw;
				}
			}
		}

		public static void Remove(Context context)
		{
			TryDeleteDirectory(DirectoryPath(context));
			TryDeleteDirectory(DirectoryPath(context) + ".importing");
			LauncherPrefs.ClearCustomDriver(context);
			LauncherPrefs.SetCustomDriverEnabled(context, false);
		}

		private static string Text(JsonElement root, string property) =>
			root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
				? value.GetString() ?? ""
				: "";

		private static double? Number(JsonElement root, string property)
		{
			if (!root.TryGetProperty(property, out JsonElement value))
			{
				return null;
			}
			if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
			{
				return number;
			}
			if (value.ValueKind == JsonValueKind.String
				&& double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
					System.Globalization.CultureInfo.InvariantCulture, out number))
			{
				return number;
			}
			return null;
		}

		private static string Clean(string? text)
		{
			if (string.IsNullOrWhiteSpace(text))
			{
				return "";
			}
			string cleaned = new(text.Where(c => !char.IsControl(c)).ToArray());
			cleaned = cleaned.Trim();
			return cleaned.Length <= 80 ? cleaned : cleaned[..80];
		}

		private static bool IsArm64Elf(string path)
		{
			using FileStream stream = File.OpenRead(path);
			Span<byte> header = stackalloc byte[20];
			if (stream.Read(header) != header.Length)
			{
				return false;
			}
			return header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F'
				&& header[4] == 2 && header[5] == 1
				&& header[18] == 0xB7 && header[19] == 0x00;
		}

		private static void TryDeleteDirectory(string path)
		{
			try
			{
				if (System.IO.Directory.Exists(path))
				{
					System.IO.Directory.Delete(path, recursive: true);
				}
			}
			catch (Exception e)
			{
				Log.Warn(GameActivity.LogTag, $"Couldn't remove {path}: {e.Message}");
			}
		}
	}
}
