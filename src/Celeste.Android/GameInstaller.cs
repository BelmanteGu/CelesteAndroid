using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Android.Content;
using Android.Database;
using Android.Graphics;
using Android.OS;
using Android.Provider;
using Android.Util;
using CelesteAndroid.Patcher;
using Microsoft.Win32.SafeHandles;
using Path = System.IO.Path;
using Uri = Android.Net.Uri;

namespace CelesteAndroid
{
	/// <summary>
	/// Importa os arquivos do jogo do usuário para o armazenamento interno do app e prepara tudo para rodar:
	/// cópia (pasta, .zip ou assets do APK pessoal) → patch com MonoMod → fundo das faixas laterais.
	/// </summary>
	public sealed class GameInstaller
	{
		private const string GameAssetsRoot = "game";
		private const string PatcherAssetName = "Celeste.Android.mm.dll";
		private const int BufferSize = 1 << 20;

		/// <summary>Folga pedida além do jogo em si: patch, fundo das faixas laterais e margem.</summary>
		private const long MarginBytes = 64L << 20;

		private readonly Context context;
		private readonly Action<string, float> progress;
		private readonly byte[] buffer = new byte[BufferSize];

		public GameInstaller(Context context, Action<string, float> progress)
		{
			this.context = context;
			this.progress = progress;
		}

		private static string Files(Context context) => context.FilesDir!.AbsolutePath;
		public static string GameDir(Context context) => Path.Combine(Files(context), "Celeste");
		public static string PatchedDll(Context context) => Path.Combine(Files(context), "patched", "Celeste.dll");
		public static string BackgroundPng(Context context) => Path.Combine(Files(context), "background.png");
		public static string UserDir(Context context) => Path.Combine(Files(context), "userdata");

		/// <summary>Assinatura do patch que gerou o Celeste.dll instalado (ver IsPatchCurrent).</summary>
		public static string PatchStampPath(Context context) =>
			Path.Combine(Files(context), "patched", "patch.stamp");

		public static bool IsInstalled(Context context) =>
			File.Exists(PatchedDll(context)) && Directory.Exists(Path.Combine(GameDir(context), "Content"));

		/// <summary>
		/// O patch que está no APK ainda é o que gerou o Celeste.dll instalado?
		/// Um APK atualizado pode trazer um módulo de patches novo (mais correções, chaves de
		/// AppContext novas), e o Celeste.dll antigo continuaria rodando sem elas: nesse caso o
		/// launcher refaz o patch no aparelho antes de deixar jogar.
		/// </summary>
		public static bool IsPatchCurrent(Context context)
		{
			string stamp = PatchStampPath(context);
			if (!File.Exists(stamp))
			{
				return false;
			}
			string? current = CurrentPatchStamp(context);
			return current != null && File.ReadAllText(stamp).Trim() == current;
		}

		/// <summary>
		/// Identidade do módulo de patches (Celeste.Android.mm.dll) empacotado no APK: o hash muda
		/// sempre que a lógica do patch muda. Lido dos assets, então vale tanto para o que está
		/// instalado quanto para o que o APK trouxe.
		/// </summary>
		public static string? CurrentPatchStamp(Context context)
		{
			try
			{
				using Stream module = context.Assets!.Open("patcher/" + PatcherAssetName);
				return Hash(module);
			}
			catch (Exception e)
			{
				// APK sem o módulo (não deveria acontecer): quem decide é o Patch(), com erro claro.
				Log.Warn(GameActivity.LogTag, "Não deu para ler o módulo de patches do APK: " + e.Message);
				return null;
			}
		}

		private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream))[..16];

		private static string HashFile(string path)
		{
			using FileStream stream = File.OpenRead(path);
			return Hash(stream);
		}

		/// <summary>APK pessoal: o jogo vem nos assets (build com -p:EmbedGame=true).</summary>
		public static bool HasEmbeddedGame(Context context) =>
			context.Assets!.List(GameAssetsRoot)?.Contains("Celeste.exe") == true;

		#region Importação sem seletor de arquivos (TV)

		// A Google TV não traz um seletor de arquivos: o ACTION_OPEN_DOCUMENT_* resolve para um stub
		// que só mostra um aviso. O jogo e os saves vão e vêm por pastas do próprio app no armazenamento
		// externo (sem permissão) ou, com "All files access", pela pasta Download e por pendrives.

		private const string SavesFolder = "Saves";

		/// <summary>Pastas do app em cada volume (interno e pendrives), criadas se preciso.</summary>
		public static string[] TransferDirs(Context context) =>
			(context.GetExternalFilesDirs(null) ?? Array.Empty<Java.IO.File>())
				.Where(d => d != null)
				.Select(d => d.AbsolutePath)
				.ToArray();

		public const string AllFilesCommand = "adb shell appops set org.celesteandroid.celeste MANAGE_EXTERNAL_STORAGE allow";

		/// <summary>
		/// "All files access": a TV não tem a tela para concedê-lo, então vem por adb (AllFilesCommand).
		/// Com ele o app também olha a pasta Download e os pendrives (/storage/*).
		/// </summary>
		public static bool HasAllFilesAccess() => OperatingSystem.IsAndroidVersionAtLeast(30) && Android.OS.Environment.IsExternalStorageManager;

		/// <summary>Onde procurar o jogo: as pastas do app e, com acesso total, Download e os pendrives.</summary>
		private static IEnumerable<string> SearchRoots(Context context)
		{
			IEnumerable<string> shared = !HasAllFilesAccess()
				? Enumerable.Empty<string>()
				: new[] { "/sdcard/Download", "/sdcard" }
					.Concat(Safe(() => Directory.GetDirectories("/storage"))
						.Where(d => Path.GetFileName(d) is not ("emulated" or "self" or "sdcard0")));
			return TransferDirs(context).Concat(shared).Where(Directory.Exists);
		}

		private static T[] Safe<T>(Func<T[]> list)
		{
			try
			{
				return list();
			}
			catch (Exception e) when (e is UnauthorizedAccessException or IOException)
			{
				return Array.Empty<T>();
			}
		}

		/// <summary>Procura o jogo (pasta com Celeste.exe + Content, ou um .zip) nas pastas de transferência.</summary>
		private static (string path, bool isZip)? FindLocalGame(Context context)
		{
			foreach (string dir in SearchRoots(context))
			{
				string? folder = FindGameFolder(dir, depth: 2);
				if (folder != null)
					return (folder, false);
				string? zip = Safe(() => Directory.GetFiles(dir, "*.zip")).FirstOrDefault(IsGameZip);
				if (zip != null)
					return (zip, true);
			}
			return null;
		}

		/// <summary>Só considera o .zip que tem o Celeste.exe dentro (a pasta Download tem outros).</summary>
		private static bool IsGameZip(string path)
		{
			try
			{
				using ZipArchive zip = ZipFile.OpenRead(path);
				return zip.Entries.Any(e => e.Name.Equals("Celeste.exe", StringComparison.OrdinalIgnoreCase));
			}
			catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
			{
				return false;
			}
		}

		private static string? FindGameFolder(string dir, int depth)
		{
			if (File.Exists(Path.Combine(dir, "Celeste.exe")) && Directory.Exists(Path.Combine(dir, "Content")))
				return dir;
			if (depth == 0)
				return null;
			// "Android" guarda os dados dos apps (e o acesso é negado).
			return Safe(() => Directory.GetDirectories(dir))
				.Where(d => Path.GetFileName(d) != "Android")
				.Select(d => FindGameFolder(d, depth - 1))
				.FirstOrDefault(d => d != null);
		}

		/// <summary>Importa o jogo que estiver nas pastas de transferência.</summary>
		public void ImportLocalGame()
		{
			progress("Looking for Celeste…", -1);
			(string path, bool isZip)? found = FindLocalGame(context);
			if (found is not var (path, isZip))
			{
				throw new InstallException("Celeste not found. Copy the game folder (FNA version) or its .zip to "
					+ string.Join(" or ", TransferDirs(context)) + (HasAllFilesAccess() ? " (or Download, or a USB drive)" : "")
					+ ", then try again.");
			}
			if (isZip)
			{
				using FileStream stream = File.OpenRead(path);
				ImportZip(stream);
				return;
			}
			CheckFnaBuild(File.Exists(Path.Combine(path, "FNA.dll")));
			var files = new List<string> { "Celeste.exe" };
			CollectLocal(Path.Combine(path, "Content"), "Content", files);
			EnsureFreeSpace(files.Sum(f => new FileInfo(Path.Combine(path, f)).Length));
			CopyAll(files.Select(f =>
			{
				string full = Path.Combine(path, f);
				return (f, new FileInfo(full).Length, (Func<Stream>)(() => File.OpenRead(full)));
			}));
		}

		private static void CollectLocal(string dir, string relative, List<string> files)
		{
			files.AddRange(Directory.EnumerateFiles(dir).Select(f => relative + "/" + Path.GetFileName(f)));
			foreach (string sub in Directory.EnumerateDirectories(dir))
				CollectLocal(sub, relative + "/" + Path.GetFileName(sub), files);
		}

		/// <summary>Saves do PC: .celeste em "Saves" (ou na raiz) das pastas de transferência.</summary>
		public int ImportLocalSaves()
		{
			progress("Looking for save files…", -1);
			string[] saves = SearchRoots(context)
				.SelectMany(d => new[] { Path.Combine(d, SavesFolder), d })
				.Where(Directory.Exists)
				.SelectMany(d => Directory.EnumerateFiles(d, "*.celeste"))
				.ToArray();
			return InstallSaves(saves.Select(f => (Path.GetFileName(f), (Func<Stream>)(() => File.OpenRead(f)))));
		}

		/// <summary>Copia os saves para "Saves" na pasta de transferência do armazenamento interno.</summary>
		public int ExportLocalSaves(out string destination)
		{
			progress("Exporting saves…", -1);
			string source = Path.Combine(UserDir(context), "Celeste", "Saves");
			string[] saves = Directory.Exists(source) ? Directory.GetFiles(source, "*.celeste") : Array.Empty<string>();
			if (saves.Length == 0)
				throw new InstallException("There are no saves to export yet.");
			destination = Path.Combine(TransferDirs(context).FirstOrDefault()
				?? throw new InstallException("No storage available to export to."), SavesFolder);
			Directory.CreateDirectory(destination);
			foreach (string save in saves)
				File.Copy(save, Path.Combine(destination, Path.GetFileName(save)), overwrite: true);
			return saves.Length;
		}

		#endregion

		#region Importação

		/// <summary>Pasta escolhida pelo usuário (ACTION_OPEN_DOCUMENT_TREE).</summary>
		public void ImportFolder(Uri treeUri)
		{
			progress("Looking for Celeste in the folder…", -1);
			ContentResolver resolver = context.ContentResolver!;
			string rootId = DocumentsContract.GetTreeDocumentId(treeUri)!;

			Doc root = FindGameRoot(treeUri, new Doc(rootId, "", true, 0), depth: 3)
				?? throw new InstallException("Couldn't find Celeste.exe and the Content folder there.");
			List<Doc> top = ListChildren(treeUri, root.Id);
			CheckFnaBuild(top.Any(d => d.Name.Equals("FNA.dll", StringComparison.OrdinalIgnoreCase)));

			var files = new List<(Doc doc, string relative)>();
			files.Add((top.First(d => d.Name == "Celeste.exe"), "Celeste.exe"));
			CollectFiles(treeUri, top.First(d => d.Name == "Content" && d.IsDir), "Content", files);

			long total = 0;
			foreach ((Doc doc, string _) in files)
			{
				if (doc.Size < 0)
				{
					total = -1;
					break;
				}
				total += doc.Size;
			}
			EnsureFreeSpace(total < 0 ? null : total);

			CopyAll(files.Select(f => (f.relative, f.doc.Size,
				(Func<Stream>)(() => resolver.OpenInputStream(DocumentsContract.BuildDocumentUriUsingTree(treeUri, f.doc.Id)!)!))));
		}

		/// <summary>.zip escolhido pelo usuário (ex.: o zip Linux do itch.io).</summary>
		public void ImportZip(Uri zipUri)
		{
			progress("Reading the .zip…", -1);
			using var pfd = context.ContentResolver!.OpenFileDescriptor(zipUri, "r")
				?? throw new InstallException("Couldn't open the file.");
			using var stream = new FileStream(new SafeFileHandle(pfd.DetachFd(), ownsHandle: true), FileAccess.Read);
			ImportZip(stream);
		}

		private void ImportZip(Stream stream)
		{
			using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

			ZipArchiveEntry exe = zip.Entries
				.Where(e => e.Name.Equals("Celeste.exe", StringComparison.OrdinalIgnoreCase))
				.OrderBy(e => e.FullName.Length)
				.FirstOrDefault() ?? throw new InstallException("This .zip doesn't contain Celeste.exe.");
			string prefix = exe.FullName[..^exe.Name.Length];
			CheckFnaBuild(zip.GetEntry(prefix + "FNA.dll") != null);

			var entries = zip.Entries
				.Where(e => e == exe || (e.FullName.StartsWith(prefix + "Content/", StringComparison.Ordinal) && e.Name.Length > 0))
				.ToList();
			EnsureFreeSpace(entries.Sum(e => e.Length));
			CopyAll(entries.Select(e => (e.FullName[prefix.Length..], e.Length, (Func<Stream>)e.Open)));
		}

		/// <summary>APK pessoal: copia o jogo embutido nos assets.</summary>
		public void ImportEmbedded()
		{
			progress("Preparing the bundled game…", -1);
			// O APK é praticamente o jogo embutido: serve de estimativa (conservadora) do tamanho.
			EnsureFreeSpace(ApkBytes());
			var files = new List<string>();
			CollectAssets(GameAssetsRoot, files);
			CopyAll(files.Select(f => (f[(GameAssetsRoot.Length + 1)..], -1L, (Func<Stream>)(() => context.Assets!.Open(f)))));
		}

		/// <summary>
		/// Saves do PC (ou de outro aparelho): uma pasta com os .celeste, ou a pasta do jogo com Saves/ dentro.
		/// Os saves atuais vão para Backups/ antes de serem substituídos.
		/// </summary>
		public int ImportSaves(Uri treeUri)
		{
			progress("Looking for save files…", -1);
			string rootId = DocumentsContract.GetTreeDocumentId(treeUri)!;
			List<Doc> files = ListChildren(treeUri, rootId);
			Doc? savesDir = files.FirstOrDefault(d => d.IsDir && d.Name.Equals("Saves", StringComparison.OrdinalIgnoreCase));
			if (savesDir is Doc dir)
				files = ListChildren(treeUri, dir.Id);
			List<Doc> saves = files.Where(d => !d.IsDir && d.Name.EndsWith(".celeste", StringComparison.OrdinalIgnoreCase)).ToList();
			return InstallSaves(saves.Select(save => (save.Name,
				(Func<Stream>)(() => context.ContentResolver!.OpenInputStream(DocumentsContract.BuildDocumentUriUsingTree(treeUri, save.Id)!)!))));
		}

		/// <summary>Copia os saves (.celeste) para o jogo; os atuais vão para Backups/ antes de serem substituídos.</summary>
		private int InstallSaves(IEnumerable<(string name, Func<Stream> open)> saves)
		{
			var list = saves.ToList();
			if (list.Count == 0)
				throw new InstallException("No .celeste save files in that folder.");

			string target = Path.Combine(UserDir(context), "Celeste", "Saves");
			string backup = Path.Combine(UserDir(context), "Celeste", "Backups");
			Directory.CreateDirectory(target);
			Directory.CreateDirectory(backup);
			foreach (string existing in Directory.GetFiles(target, "*.celeste"))
				File.Copy(existing, Path.Combine(backup, Path.GetFileName(existing)), overwrite: true);

			foreach ((string name, Func<Stream> open) in list)
			{
				using Stream input = open();
				using FileStream output = File.Create(Path.Combine(target, name));
				input.CopyTo(output);
			}
			return list.Count;
		}

		/// <summary>
		/// Copia os .celeste daqui para uma pasta escolhida pelo jogador (issue #6), para levar o
		/// progresso de volta ao PC: o conteúdo vai na pasta Saves do jogo no PC. Arquivos com o mesmo
		/// nome na pasta de destino são substituídos.
		/// </summary>
		public int ExportSaves(Uri treeUri)
		{
			progress("Exporting saves…", -1);
			string source = Path.Combine(UserDir(context), "Celeste", "Saves");
			string[] saves = Directory.Exists(source) ? Directory.GetFiles(source, "*.celeste") : Array.Empty<string>();
			if (saves.Length == 0)
				throw new InstallException("There are no saves to export yet.");

			ContentResolver resolver = context.ContentResolver!;
			string rootId = DocumentsContract.GetTreeDocumentId(treeUri)!;
			Uri parent = DocumentsContract.BuildDocumentUriUsingTree(treeUri, rootId)!;
			List<Doc> existing = ListChildren(treeUri, rootId);

			foreach (string save in saves)
			{
				string name = Path.GetFileName(save);
				Doc? same = existing.FirstOrDefault(d => !d.IsDir && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
				Uri? target = same is Doc doc
					? DocumentsContract.BuildDocumentUriUsingTree(treeUri, doc.Id)
					: DocumentsContract.CreateDocument(resolver, parent, "application/octet-stream", name);
				if (target == null)
					throw new InstallException($"Could not create {name} in that folder.");
				// "wt": trunca o arquivo existente em vez de escrever por cima do começo dele.
				using Stream output = resolver.OpenOutputStream(target, "wt")
					?? throw new InstallException($"Could not write {name} in that folder.");
				using FileStream input = File.OpenRead(save);
				input.CopyTo(output);
			}
			return saves.Length;
		}

		private void CheckFnaBuild(bool hasFna)
		{
			if (!hasFna)
			{
				throw new InstallException(
					"This is the XNA version of Celeste. On Steam, enable the \"fna\" beta " +
					"(Properties → Betas) and copy the folder again, or use the Linux .zip from itch.io.");
			}
		}

		private void CopyAll(IEnumerable<(string relative, long size, Func<Stream> open)> source)
		{
			var files = source.ToList();
			long total = Math.Max(1, files.Sum(f => Math.Max(0, f.size)));
			long done = 0;

			// A cópia vai para um diretório ao lado e o jogo instalado só é substituído no fim:
			// se a importação falhar no meio (falta de espaço, app fechado), o que já estava
			// instalado continua funcionando e a sobra é apagada.
			string staging = GameDir(context) + ".importing";
			TryDeleteDirectory(staging);

			try
			{
				for (int i = 0; i < files.Count; i++)
				{
					var (relative, size, open) = files[i];
					string dest = Path.Combine(staging, relative.Replace('\\', '/'));
					Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
					using (Stream input = open())
					using (FileStream output = File.Create(dest))
					{
						int read;
						while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
						{
							output.Write(buffer, 0, read);
							done += read;
						}
					}
					// Sem tamanho conhecido (assets), o progresso segue a contagem de arquivos.
					float fraction = size >= 0 ? done / (float)total : (i + 1) / (float)files.Count;
					if (i % 8 == 0 || i == files.Count - 1)
						progress($"Copying game files… {i + 1}/{files.Count}", fraction);
				}

				if (!File.Exists(Path.Combine(staging, "Celeste.exe")) || !Directory.Exists(Path.Combine(staging, "Content")))
					throw new InstallException("The copy is incomplete.");

				string gameDir = GameDir(context);
				if (Directory.Exists(gameDir))
					Directory.Delete(gameDir, recursive: true);
				Directory.Move(staging, gameDir);
			}
			catch
			{
				// A cópia parcial pode passar de 1 GB: não deixa para trás.
				TryDeleteDirectory(staging);
				throw;
			}
		}

		#endregion

		#region Espaço em disco

		/// <summary>
		/// Confere se a nova cópia cabe antes de começar: o jogo instalado só é substituído no
		/// fim, então o pico é (cópia atual + cópia nova) — melhor avisar agora do que falhar no
		/// meio de 1 GB de cópia.
		/// </summary>
		private void EnsureFreeSpace(long? sourceBytes)
		{
			if (sourceBytes == null)
				return;
			long? available = AvailableBytes(Files(context));
			if (available == null)
				return;

			long installed = DirectoryBytes(GameDir(context));
			long needed = sourceBytes.Value + installed + MarginBytes;
			if (available.Value >= needed)
				return;

			// Sobra de uma importação interrompida é o primeiro lugar onde procurar espaço.
			string staging = GameDir(context) + ".importing";
			if (Directory.Exists(staging))
			{
				Log.Info(GameActivity.LogTag, "Apagando sobra de importação para liberar espaço…");
				TryDeleteDirectory(staging);
				available = AvailableBytes(Files(context)) ?? available;
				installed = DirectoryBytes(GameDir(context));
				needed = sourceBytes.Value + installed + MarginBytes;
				if (available.Value >= needed)
					return;
			}

			throw new InstallException(
				$"Not enough free space: about {Size(needed)} needed " +
				$"({Size(sourceBytes.Value)} for the new copy" +
				(installed > 0 ? $" + {Size(installed)} for the current one, which is only replaced at the end" : "") +
				$", plus {Size(MarginBytes)} for patching), but only {Size(available.Value)} is free. " +
				"Free up some space and try again."
			);
		}

		/// <summary>Espaço livre no volume do armazenamento interno (null se o Android não informar).</summary>
		private static long? AvailableBytes(string path)
		{
			try
			{
				return new StatFs(path).AvailableBytes;
			}
			catch (Exception e)
			{
				Log.Warn(GameActivity.LogTag, "Não deu para consultar o espaço livre: " + e.Message);
				return null;
			}
		}

		private static long DirectoryBytes(string path)
		{
			if (!Directory.Exists(path))
				return 0;
			long total = 0;
			try
			{
				foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
					total += new FileInfo(file).Length;
			}
			catch (IOException)
			{
				// Medida parcial serve: é só para avisar antes de encher o aparelho.
			}
			return total;
		}

		/// <summary>O APK pessoal é praticamente o jogo embutido: estimativa conservadora.</summary>
		private long? ApkBytes()
		{
			try
			{
				string? apk = context.ApplicationInfo!.SourceDir;
				return apk == null ? null : new Java.IO.File(apk).Length();
			}
			catch (Exception)
			{
				return null;
			}
		}

		private static string Size(long bytes) =>
			bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):F1} GB" : $"{bytes / (1L << 20)} MB";

		private static void TryDeleteDirectory(string path)
		{
			try
			{
				if (Directory.Exists(path))
					Directory.Delete(path, recursive: true);
			}
			catch (Exception e)
			{
				Log.Warn(GameActivity.LogTag, $"Não deu para apagar {path}: {e.Message}");
			}
		}

		#endregion

		#region Patch e fundo

		/// <summary>Gera o Celeste.dll que roda no .NET do Android (MonoMod, no próprio aparelho).</summary>
		public void Patch()
		{
			progress("Adapting the game for Android…", -1);
			string patcherDir = Path.Combine(context.CacheDir!.AbsolutePath, "patcher");
			Directory.CreateDirectory(patcherDir);
			foreach (string asset in context.Assets!.List("patcher")!)
			{
				using Stream input = context.Assets.Open("patcher/" + asset);
				using FileStream output = File.Create(Path.Combine(patcherDir, asset));
				input.CopyTo(output);
			}

			string patched = PatchedDll(context);
			string staging = patched + ".tmp";
			CelestePatcher.Patch(
				Path.Combine(GameDir(context), "Celeste.exe"),
				Path.Combine(patcherDir, "Celeste.Android.mm.dll"),
				staging,
				new[] { patcherDir },
				msg => Log.Info(GameActivity.LogTag, msg)
			);
			File.Move(staging, patched, overwrite: true);
			// O MonoMod também grava símbolos de depuração (.mdb) que não usamos.
			foreach (string leftover in Directory.GetFiles(Path.GetDirectoryName(patched)!, "*.mdb"))
				File.Delete(leftover);
			// Assinatura do módulo que gerou este Celeste.dll: quando o APK trouxer um módulo de
			// patches diferente, o launcher refaz o patch sozinho (ver IsPatchCurrent).
			File.WriteAllText(PatchStampPath(context), HashFile(Path.Combine(patcherDir, PatcherAssetName)));
		}

		/// <summary>Versão desfocada e escurecida da key art do jogo, para as faixas laterais.</summary>
		public void PrepareBackground()
		{
			string art = Path.Combine(GameDir(context), "Content", "Graphics", "SplashScreen.png");
			if (!File.Exists(art))
				return;
			progress("Generating the background…", -1);

			const int width = 192, height = 108;
			using Bitmap decoded = BitmapFactory.DecodeFile(art, new BitmapFactory.Options { InSampleSize = 8 })!;
			using Bitmap small = Bitmap.CreateScaledBitmap(decoded, width, height, true)!;
			int[] pixels = new int[width * height];
			small.GetPixels(pixels, 0, width, 0, 0, width, height);

			// Três passadas de box blur ≈ desfoque gaussiano; depois escurece para não competir com o jogo.
			for (int pass = 0; pass < 3; pass++)
			{
				BoxBlur(pixels, width, height, radius: 7, horizontal: true);
				BoxBlur(pixels, width, height, radius: 7, horizontal: false);
			}
			for (int i = 0; i < pixels.Length; i++)
			{
				int p = pixels[i];
				pixels[i] = unchecked((int)0xFF000000)
					| (((p >> 16) & 0xFF) * 38 / 100) << 16
					| (((p >> 8) & 0xFF) * 38 / 100) << 8
					| ((p & 0xFF) * 38 / 100);
			}

			using Bitmap result = Bitmap.CreateBitmap(pixels, width, height, Bitmap.Config.Argb8888!)!;
			using FileStream output = File.Create(BackgroundPng(context));
			result.Compress(Bitmap.CompressFormat.Png!, 100, output);
		}

		private static void BoxBlur(int[] pixels, int width, int height, int radius, bool horizontal)
		{
			int lines = horizontal ? height : width;
			int length = horizontal ? width : height;
			int[] line = new int[length];
			for (int l = 0; l < lines; l++)
			{
				int Index(int i) => horizontal ? l * width + i : i * width + l;
				for (int i = 0; i < length; i++)
					line[i] = pixels[Index(i)];

				for (int i = 0; i < length; i++)
				{
					int r = 0, g = 0, b = 0, count = 0;
					for (int k = Math.Max(0, i - radius); k <= Math.Min(length - 1, i + radius); k++)
					{
						int p = line[k];
						r += (p >> 16) & 0xFF;
						g += (p >> 8) & 0xFF;
						b += p & 0xFF;
						count++;
					}
					pixels[Index(i)] = unchecked((int)0xFF000000) | (r / count) << 16 | (g / count) << 8 | (b / count);
				}
			}
		}

		#endregion

		#region SAF / assets

		private readonly record struct Doc(string Id, string Name, bool IsDir, long Size);

		private List<Doc> ListChildren(Uri treeUri, string parentId)
		{
			var result = new List<Doc>();
			Uri children = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentId)!;
			string[] projection =
			{
				DocumentsContract.Document.ColumnDocumentId,
				DocumentsContract.Document.ColumnDisplayName,
				DocumentsContract.Document.ColumnMimeType,
				DocumentsContract.Document.ColumnSize,
			};
			using ICursor? cursor = context.ContentResolver!.Query(children, projection, null, null, null);
			while (cursor != null && cursor.MoveToNext())
			{
				result.Add(new Doc(
					cursor.GetString(0)!,
					cursor.GetString(1) ?? "",
					cursor.GetString(2) == DocumentsContract.Document.MimeTypeDir,
					cursor.IsNull(3) ? -1 : cursor.GetLong(3)
				));
			}
			return result;
		}

		/// <summary>Aceita a própria pasta do jogo ou uma pasta acima dela (ex.: "common" da Steam).</summary>
		private Doc? FindGameRoot(Uri treeUri, Doc dir, int depth)
		{
			List<Doc> children = ListChildren(treeUri, dir.Id);
			if (children.Any(c => c.Name == "Celeste.exe") && children.Any(c => c.Name == "Content" && c.IsDir))
				return dir;
			if (depth == 0)
				return null;
			foreach (Doc child in children.Where(c => c.IsDir))
			{
				Doc? found = FindGameRoot(treeUri, child, depth - 1);
				if (found != null)
					return found;
			}
			return null;
		}

		private void CollectFiles(Uri treeUri, Doc dir, string relative, List<(Doc, string)> files)
		{
			foreach (Doc child in ListChildren(treeUri, dir.Id))
			{
				string path = relative + "/" + child.Name;
				if (child.IsDir)
					CollectFiles(treeUri, child, path, files);
				else
					files.Add((child, path));
			}
		}

		private void CollectAssets(string path, List<string> files)
		{
			string[] children = context.Assets!.List(path) ?? Array.Empty<string>();
			if (children.Length == 0)
			{
				files.Add(path);
				return;
			}
			foreach (string child in children)
				CollectAssets(path + "/" + child, files);
		}

		#endregion
	}

	public sealed class InstallException(string message) : Exception(message);
}
