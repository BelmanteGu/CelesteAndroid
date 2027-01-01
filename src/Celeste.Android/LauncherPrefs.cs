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

		/// <summary>Driver gráfico forçado ("OpenGL" para OpenGL ES; vazio = Vulkan).</summary>
		public const string DriverKey = "driver";

		/// <summary>Controles na tela ("1"/"0"). Ligados por padrão.</summary>
		public const string TouchKey = "touch";

		/// <summary>Widescreen ("1"/"0"): o jogo ocupa a tela toda em vez de 16:9. Ligado por padrão.</summary>
		public const string WidescreenKey = "wide";

		/// <summary>
		/// Abrir o jogo direto ("1"/"0"), sem passar pela tela do Play. Desligado por padrão: a tela
		/// inicial é onde ficam o backup dos saves e a importação dos saves do PC.
		/// </summary>
		public const string DirectStartKey = "direct";

		/// <summary>Posição dos controles (ver TouchLayoutSpec.Encode); vazio = padrão.</summary>
		public const string TouchLayoutKey = "touch_layout";

		private static ISharedPreferences Get(Context context) =>
			context.GetSharedPreferences(FileName, FileCreationMode.Private)!;

		/// <summary>Na TV o padrão é OpenGL ES: o Vulkan do PowerVR do Google TV Streamer corrompe os sprites.</summary>
		public static string? Driver(Context context) =>
			Get(context).GetString(DriverKey, DeviceKind.IsTelevision(context) ? "OpenGL" : "");

		public static void SetDriver(Context context, string driver) =>
			Get(context).Edit()!.PutString(DriverKey, driver)!.Apply();

		/// <summary>Os controles de toque vêm ligados: sem eles o jogo não tem como ser jogado
		/// no celular sem um controle conectado. Na TV ficam sempre desligados.</summary>
		public static bool TouchControls(Context context) =>
			!DeviceKind.IsTelevision(context) && Get(context).GetString(TouchKey, "1") != "0";

		public static void SetTouchControls(Context context, bool enabled) =>
			Get(context).Edit()!.PutString(TouchKey, enabled ? "1" : "0")!.Apply();

		/// <summary>Na TV fica sempre desligado: sem o atalho de toque longo, não haveria como voltar às configurações.</summary>
		public static bool DirectStart(Context context) =>
			!DeviceKind.IsTelevision(context) && Get(context).GetString(DirectStartKey, "0") == "1";

		public static void SetDirectStart(Context context, bool enabled) =>
			Get(context).Edit()!.PutString(DirectStartKey, enabled ? "1" : "0")!.Apply();

		public static bool Widescreen(Context context) => Get(context).GetString(WidescreenKey, "1") != "0";

		public static void SetWidescreen(Context context, bool enabled) =>
			Get(context).Edit()!.PutString(WidescreenKey, enabled ? "1" : "0")!.Apply();

		public static string TouchLayout(Context context) => Get(context).GetString(TouchLayoutKey, "") ?? "";

		public static void SetTouchLayout(Context context, string layout) =>
			Get(context).Edit()!.PutString(TouchLayoutKey, layout)!.Apply();
	}
}
