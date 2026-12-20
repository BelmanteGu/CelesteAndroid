using Android.Content;

namespace CelesteAndroid
{
	/// <summary>
	/// Preferências do launcher. Ficam no mesmo arquivo usado pelo host do jogo
	/// (CelesteLauncher), por isso as chaves estão aqui em um lugar só.
	/// </summary>
	internal static class LauncherPrefs
	{
		// Nomes das chaves com o sufixo "Key": os métodos de leitura são Driver/TouchControls,
		// e um campo com o mesmo nome de um método não compila (CS0102).
		public const string FileName = "launcher";

		/// <summary>API gráfica forzada: "OpenGL" (OpenGL ES) o vacío (Vulkan, por defecto).</summary>
		public const string DriverKey = "driver";

		/// <summary>API por defecto: SDL_GPU → Vulkan del sistema.</summary>
		public const string DriverSystem = "";

		/// <summary>Fuerza OpenGL ES (FNA3D_FORCE_DRIVER=OpenGL).</summary>
		public const string DriverOpenGL = "OpenGL";

		/// <summary>Modo efectivo que se pasa al juego: Vulkan con el paquete importado (ver DriverStore).</summary>
		public const string DriverCustom = "Custom";

		/// <summary>Usar el driver Vulkan importado cuando la API es Vulkan ("1"/"0").</summary>
		public const string CustomDriverEnabledKey = "custom_driver_enabled";

		/// <summary>Driver Vulkan personalizado importado (vazio = nenhum).</summary>
		public const string CustomDriverNameKey = "custom_driver_name";
		public const string CustomDriverLibraryKey = "custom_driver_library";
		public const string CustomDriverVersionKey = "custom_driver_version";

		/// <summary>Controles na tela ("1"/"0"). Ligados por padrão.</summary>
		public const string TouchKey = "touch";

		/// <summary>Fast CPU ("1"/"0"): hilo del juego en los núcleos rápidos y auxiliares en los pequeños. Activado por defecto.</summary>
		public const string FastCpuKey = "thread_split";

		/// <summary>Widescreen ("1"/"0"): o jogo ocupa a tela toda em vez de 16:9. Ligado por padrão.</summary>
		public const string WidescreenKey = "wide";

		/// <summary>
		/// Abrir o jogo direto ("1"/"0"), sem passar pela tela do Play. Desligado por padrão: a tela
		/// inicial é onde ficam o backup dos saves e a importação dos saves do PC.
		/// </summary>
		public const string DirectStartKey = "direct";

		/// <summary>Límite de FPS del juego ("fps_limit" en un archivo aparte, solo escrito por el proceso :game).</summary>
		public const string FpsLimitKey = "fps_limit";

		/// <summary>Posição dos controles (ver TouchLayoutSpec.Encode); vazio = padrão.</summary>
		public const string TouchLayoutKey = "touch_layout";

		private static ISharedPreferences Get(Context context) =>
			context.GetSharedPreferences(FileName, FileCreationMode.Private)!;

		/// <summary>API gráfica elegida: true = OpenGL ES; false = Vulkan.</summary>
		public static bool UseOpenGL(Context context) => Get(context).GetString(DriverKey, "") == DriverOpenGL;

		public static void SetUseOpenGL(Context context, bool enabled)
		{
			ISharedPreferences prefs = Get(context);
			NormalizeLegacy(prefs);
			prefs.Edit()!.PutString(DriverKey, enabled ? DriverOpenGL : DriverSystem)!.Apply();
		}

		/// <summary>Usar el driver Vulkan importado (solo vale con la API en Vulkan).</summary>
		public static bool CustomDriverEnabled(Context context)
		{
			ISharedPreferences prefs = Get(context);
			return prefs.Contains(CustomDriverEnabledKey)
				? prefs.GetString(CustomDriverEnabledKey, "0") == "1"
				: prefs.GetString(DriverKey, "") == DriverCustom;
		}

		public static void SetCustomDriverEnabled(Context context, bool enabled)
		{
			ISharedPreferences prefs = Get(context);
			NormalizeLegacy(prefs);
			prefs.Edit()!.PutString(CustomDriverEnabledKey, enabled ? "1" : "0")!.Apply();
		}

		/// <summary>Modo efectivo para el proceso del juego: OpenGL ES, Vulkan personalizado o Vulkan del sistema.</summary>
		public static string Driver(Context context)
		{
			if (UseOpenGL(context))
			{
				return DriverOpenGL;
			}
			return CustomDriverEnabled(context) ? DriverCustom : DriverSystem;
		}

		/// <summary>Versiones viejas guardaban "Custom" en DriverKey; lo pasa a su propia clave.</summary>
		private static void NormalizeLegacy(ISharedPreferences prefs)
		{
			if (prefs.GetString(DriverKey, "") != DriverCustom)
			{
				return;
			}
			var editor = prefs.Edit()!;
			editor.PutString(DriverKey, DriverSystem);
			if (!prefs.Contains(CustomDriverEnabledKey))
			{
				editor.PutString(CustomDriverEnabledKey, "1");
			}
			editor.Apply();
		}

		public static string CustomDriverName(Context context) => Get(context).GetString(CustomDriverNameKey, "") ?? "";

		public static string CustomDriverLibrary(Context context) => Get(context).GetString(CustomDriverLibraryKey, "") ?? "";

		public static string CustomDriverVersion(Context context) => Get(context).GetString(CustomDriverVersionKey, "") ?? "";

		public static void SetCustomDriver(Context context, string name, string library, string version) =>
			Get(context).Edit()!
				.PutString(CustomDriverNameKey, name)!
				.PutString(CustomDriverLibraryKey, library)!
				.PutString(CustomDriverVersionKey, version)!
				.Apply();

		public static void ClearCustomDriver(Context context) =>
			Get(context).Edit()!
				.Remove(CustomDriverNameKey)!
				.Remove(CustomDriverLibraryKey)!
				.Remove(CustomDriverVersionKey)!
				.Apply();

		/// <summary>Os controles de toque vêm ligados: sem eles o jogo não tem como ser jogado
		/// no celular sem um controle conectado.</summary>
		public static bool TouchControls(Context context) => Get(context).GetString(TouchKey, "1") != "0";

		public static void SetTouchControls(Context context, bool enabled) =>
			Get(context).Edit()!.PutString(TouchKey, enabled ? "1" : "0")!.Apply();

		public static bool FastCpu(Context context) => Get(context).GetString(FastCpuKey, "1") != "0";

		public static void SetFastCpu(Context context, bool enabled) =>
			Get(context).Edit()!.PutString(FastCpuKey, enabled ? "1" : "0")!.Apply();

		public static bool DirectStart(Context context) => Get(context).GetString(DirectStartKey, "0") == "1";

		public static void SetDirectStart(Context context, bool enabled) =>
			Get(context).Edit()!.PutString(DirectStartKey, enabled ? "1" : "0")!.Apply();

		public static bool Widescreen(Context context) => Get(context).GetString(WidescreenKey, "1") != "0";

		public static void SetWidescreen(Context context, bool enabled) =>
			Get(context).Edit()!.PutString(WidescreenKey, enabled ? "1" : "0")!.Apply();

		public static string TouchLayout(Context context) => Get(context).GetString(TouchLayoutKey, "") ?? "";

		public static void SetTouchLayout(Context context, string layout) =>
			Get(context).Edit()!.PutString(TouchLayoutKey, layout)!.Apply();

		// El límite de FPS lo escribe el proceso del juego (:game) mientras el launcher usa el
		// archivo "launcher" en el proceso principal; un archivo aparte evita cachés concurrentes.
		private static ISharedPreferences GetVideo(Context context) =>
			context.GetSharedPreferences("video", FileCreationMode.Private)!;

		public static int FpsLimit(Context context)
		{
			int fps = GetVideo(context).GetInt(FpsLimitKey, 60);
			return fps >= 15 && fps <= 480 ? fps : 60;
		}

		public static void SetFpsLimit(Context context, int fps)
		{
			if (fps < 15 || fps > 480)
			{
				fps = 60;
			}
			GetVideo(context).Edit()!.PutInt(FpsLimitKey, fps)!.Apply();
		}
	}
}
