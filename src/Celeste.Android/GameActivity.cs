using System;
using System.Globalization;
using System.Reflection;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Util;
using Android.Views;
using Microsoft.Xna.Framework;
using Org.Libsdl.App;

namespace CelesteAndroid
{
	/// <summary>
	/// Roda o jogo. Fica num processo próprio (":game") porque o Celeste e o FNA guardam estado estático:
	/// cada partida começa num processo novo, e o processo morre quando o jogo fecha.
	/// </summary>
	[Activity(
		Name = "org.celesteandroid.celeste.GameActivity",
		Label = "Celeste",
		Process = ":game",
		Exported = false,
		Theme = "@style/Theme.Celeste",
		ScreenOrientation = ScreenOrientation.SensorLandscape,
		LaunchMode = LaunchMode.SingleTask,
		HardwareAccelerated = true,
		ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
			| ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation
			| ConfigChanges.UiMode | ConfigChanges.Density | ConfigChanges.SmallestScreenSize)]
	public class GameActivity : SDLActivity
	{
		public const string LogTag = "CelesteAndroid";
		public const string ExtraDriver = "driver";

		// Ponte com o pad para o teclado do sistema (ver SoftwareKeyboard).
		private SoftwareKeyboard? keyboard;

		// O Java carrega SDL3 e FMOD (o FMOD precisa estar carregado antes do FMOD.init);
		// FNA3D/FAudio são carregados pelo .NET via DllImport.
		protected override string[] GetLibraries() => new[] { "SDL3", "fmod", "fmodstudio" };

		protected override void OnCreate(Bundle? savedInstanceState)
		{
			base.OnCreate(savedInstanceState);
			// O FMOD no Android precisa do Context para o áudio e para ler arquivos.
			Org.Fmod.FMOD.Init(this);

			// O pad pede o teclado do sistema por aqui (o caminho do SDL sozinho não abre o teclado
			// em vários aparelhos — ver SoftwareKeyboard) e pergunta se ele está à vista.
			keyboard = new SoftwareKeyboard(this);
			HostConfig.SoftwareKeyboard = keyboard.Set;
			HostConfig.SoftwareKeyboardVisible = keyboard.IsShown;
		}

		/// <summary>
		/// Esc de teclado físico abre a pausa, não fecha o jogo (issue #5). Quando nenhuma view
		/// trata o Esc, o Android o converte em Voltar (tecla "fallback"), e Voltar encerra a
		/// Activity. Alguns teclados Bluetooth já mandam Voltar no lugar do Esc. Nos dois casos, o
		/// Esc vai direto para o SDL.
		/// </summary>
		public override bool DispatchKeyEvent(KeyEvent? e)
		{
			if (e != null && (e.KeyCode == Keycode.Escape || IsKeyboardBack(e)))
			{
				if (e.Action == KeyEventActions.Down)
				{
					OnNativeKeyDown((int)Keycode.Escape);
				}
				else if (e.Action == KeyEventActions.Up)
				{
					OnNativeKeyUp((int)Keycode.Escape);
				}
				return true;
			}
			// Teclado físico com setas: o Android o marca como D-pad, e o SDL manda a tecla para o
			// joystick em vez do teclado. O jogo (e a tela de remapear teclas) só vê como tecla se for direto.
			if (e != null && IsArrowKey(e.KeyCode) && IsPhysicalKeyboard(e))
			{
				if (e.Action == KeyEventActions.Down)
				{
					OnNativeKeyDown((int)e.KeyCode);
				}
				else if (e.Action == KeyEventActions.Up)
				{
					OnNativeKeyUp((int)e.KeyCode);
				}
				return true;
			}
			return base.DispatchKeyEvent(e);
		}

		private static bool IsArrowKey(Keycode code) =>
			code is Keycode.DpadUp or Keycode.DpadDown or Keycode.DpadLeft or Keycode.DpadRight;

		/// <summary>Teclado alfabético de verdade: não é o controle remoto da TV nem um gamepad.</summary>
		private static bool IsPhysicalKeyboard(KeyEvent e)
		{
			InputDevice? device = e.Device;
			return device != null && !device.IsVirtual
				&& device.KeyboardType == InputKeyboardType.Alphabetic
				&& (e.Source & InputSourceType.Gamepad) != InputSourceType.Gamepad;
		}

		private static bool IsKeyboardBack(KeyEvent e)
		{
			if (e.KeyCode != Keycode.Back)
			{
				return false;
			}
			if ((e.Flags & KeyEventFlags.Fallback) != 0)
			{
				return true; // Esc sem dono convertido pelo sistema.
			}
			// Voltar vindo de um teclado alfabético de verdade (não a barra de navegação, que é
			// um dispositivo virtual, nem o botão B de um controle).
			return IsPhysicalKeyboard(e);
		}

		protected override void OnDestroy()
		{
			// O AppContext vive mais que a Activity: sem isto, ele segura a Activity destruída.
			HostConfig.SoftwareKeyboard = null;
			HostConfig.SoftwareKeyboardVisible = null;
			Org.Fmod.FMOD.Close();
			base.OnDestroy();
			if (IsFinishing)
				Process.KillProcess(Process.MyPid());
		}

		// Chamado pelo SDL na thread "SDLThread" depois que a superfície existe; substitui o SDL_main nativo.
		protected override void Main()
		{
			// O FNA/FNA3D loga no stderr, que no Android não vai para o logcat.
			FNALoggerEXT.LogInfo = msg => Log.Info(LogTag, msg);
			FNALoggerEXT.LogWarn = msg => Log.Warn(LogTag, msg);
			FNALoggerEXT.LogError = msg => Log.Error(LogTag, msg);

			// "OpenGL" força o driver GLES; o padrão é Vulkan (SDL_GPU).
			string? driver = Intent?.GetStringExtra(ExtraDriver);
			if (!string.IsNullOrEmpty(driver))
				SDL3.SDL.SDL_SetHint("FNA3D_FORCE_DRIVER", driver);

			// Só paisagem (issue #4). A janela do FNA é redimensionável, e sem esta dica o SDL pede
			// FULL_USER ao Android, sobrescrevendo o SensorLandscape do manifesto.
			SDL3.SDL.SDL_SetHint("SDL_ORIENTATIONS", "LandscapeLeft LandscapeRight");

			// Cultura invariante (issue #2): alguns pontos do jogo leem/escrevem números com a
			// cultura do sistema, e com o aparelho em árabe isso derruba o jogo na abertura. No PC o
			// jogo quase sempre roda em culturas com '.' decimal, então é o comportamento esperado.
			CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
			CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
			CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
			CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

			try
			{
				if (GameInstaller.IsInstalled(this))
				{
					CelesteLauncher.Run(this);
				}
				else
				{
					Log.Warn(LogTag, "Jogo não instalado; rodando HelloGame.");
					using HelloGame game = new();
					game.Run();
				}
			}
			catch (Exception e)
			{
				Log.Error(LogTag, (e is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : e).ToString());
				throw;
			}
		}
	}
}
