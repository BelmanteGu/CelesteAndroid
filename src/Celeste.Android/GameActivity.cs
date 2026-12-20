using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Android.App;
using Android.Content;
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
		ScreenOrientation = ScreenOrientation.UserLandscape,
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

		// Atajo del control: mantener Select/Back + Start durante 1 s vuelve al launcher.
		private Handler? mainHandler;
		private bool selectHeld;
		private bool startHeld;
		private bool comboPending;
		private bool returning;
		private int comboToken;
		private int[] supportedFps = { 30, 60 };

		// O Java carrega SDL3 e FMOD (o FMOD precisa estar carregado antes do FMOD.init);
		// FNA3D/FAudio são carregados pelo .NET via DllImport.
		protected override string[] GetLibraries() => new[] { "SDL3", "fmod", "fmodstudio" };

		protected override void OnCreate(Bundle? savedInstanceState)
		{
			base.OnCreate(savedInstanceState);
			// Paisagem nos dois sentidos respeitando o giro automático do sistema (UserLandscape):
			// com o giro ligado, alterna entre os dois lados horizontais conforme o sensor; com o
			// giro travado, fica na horizontal e o sistema pode oferecer o botão de girar. Nunca
			// vai para retrato.
			RequestedOrientation = ScreenOrientation.UserLandscape;
			supportedFps = BuildSupportedFps();
			Log.Info(LogTag, "FPS Limit options: " + string.Join(",", supportedFps));
			int startFps = NormalizeFps(LauncherPrefs.FpsLimit(this), supportedFps);
			if (startFps != LauncherPrefs.FpsLimit(this))
			{
				LauncherPrefs.SetFpsLimit(ApplicationContext!, startFps);
			}
			ApplyRefreshRate(startFps);
			// O FMOD no Android precisa do Context para o áudio e para ler arquivos.
			Org.Fmod.FMOD.Init(this);

			// O pad pede o teclado do sistema por aqui (o caminho do SDL sozinho não abre o teclado
			// em vários aparelhos — ver SoftwareKeyboard) e pergunta se ele está à vista.
			keyboard = new SoftwareKeyboard(this);
			HostConfig.SoftwareKeyboard = keyboard.Set;
			HostConfig.SoftwareKeyboardVisible = keyboard.IsShown;
			mainHandler = new Handler(Looper.MainLooper!);

			// El menú Options del juego cambia el límite de FPS: valida contra los valores
			// soportados por esta pantalla, guarda la elección y ajusta el modo de pantalla.
			HostConfig.FpsLimitChanged = fps =>
			{
				int normalized = NormalizeFps(fps, supportedFps);
				LauncherPrefs.SetFpsLimit(ApplicationContext!, normalized);
				RunOnUiThread(() =>
				{
					if (!IsFinishing && !IsDestroyed)
					{
						ApplyRefreshRate(normalized);
					}
				});
			};
		}

		/// <summary>
		/// Al minimizar (Home, recientes, pantalla apagada) SDL ya bloquea el loop del juego, pero
		/// el mixer de FMOD sigue sonando; suspende el audio y lo reanuda al volver.
		/// </summary>
		protected override void OnPause()
		{
			base.OnPause();
			CelesteLauncher.SetAudioSuspended(true);
		}

		protected override void OnResume()
		{
			base.OnResume();
			CelesteLauncher.SetAudioSuspended(false);
		}

		/// <summary>
		/// Esc de teclado físico abre a pausa, não fecha o jogo (issue #5). Quando nenhuma view
		/// trata o Esc, o Android o converte em Voltar (tecla "fallback"), e Voltar encerra a
		/// Activity. Alguns teclados Bluetooth já mandam Voltar no lugar do Esc. Nos dois casos, o
		/// Esc vai direto para o SDL.
		/// </summary>
		/// <summary>
		/// O FNA define SDL_ORIENTATIONS="LandscapeLeft LandscapeRight Portrait" por conta própria,
		/// e o SDL traduz isso para FULL_USER (que permite retrato). Ignoramos o pedido do SDL e
		/// pedimos sempre UserLandscape: só os dois lados horizontais, respeitando o giro
		/// automático/trava de rotação do sistema.
		/// </summary>
		public override void SetOrientationBis(int width, int height, bool resizable, string? hint)
		{
			RequestedOrientation = ScreenOrientation.UserLandscape;
		}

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
			if (e != null)
			{
				TrackReturnCombo(e);
			}
			return base.DispatchKeyEvent(e);
		}

		private static bool IsReturnSelect(KeyEvent e) =>
			e.KeyCode == Keycode.Back || e.KeyCode == Keycode.ButtonSelect;

		private static bool IsReturnStart(KeyEvent e) =>
			e.KeyCode == Keycode.ButtonStart || e.KeyCode == Keycode.Menu;

		/// <summary>
		/// Atajo para volver al launcher (y a la configuración) con el control: mantener
		/// Select/Back + Start durante 1 s. El botón Home de Android no llega a la app (lo
		/// intercepta el sistema), por eso la combinación. Los botones siguen yendo al juego normalmente.
		/// </summary>
		private void TrackReturnCombo(KeyEvent e)
		{
			bool select = IsReturnSelect(e);
			bool start = IsReturnStart(e);
			if (!select && !start)
			{
				return;
			}
			if (e.Action == KeyEventActions.Down)
			{
				if (e.RepeatCount > 0)
				{
					return;
				}
				if (select)
				{
					selectHeld = true;
				}
				else
				{
					startHeld = true;
				}
				if (selectHeld && startHeld && !comboPending && !returning)
				{
					comboPending = true;
					int token = ++comboToken;
					mainHandler?.PostDelayed(() =>
					{
						if (token != comboToken)
						{
							return;
						}
						comboPending = false;
						if (selectHeld && startHeld && !returning)
						{
							ReturnToLauncher();
						}
					}, 1000);
				}
			}
			else if (e.Action == KeyEventActions.Up)
			{
				if (select)
				{
					selectHeld = false;
				}
				else
				{
					startHeld = false;
				}
				if (comboPending && !(selectHeld && startHeld))
				{
					comboPending = false;
					comboToken++;
				}
			}
		}

		private void ReturnToLauncher()
		{
			if (returning || IsFinishing)
			{
				return;
			}
			returning = true;
			Log.Info(LogTag, "Atalho do controle: voltando ao launcher");
			var intent = new Intent(this, typeof(LauncherActivity));
			intent.SetAction(LauncherActivity.ActionSettings);
			intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop);
			StartActivity(intent);
			Finish();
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
			InputDevice? device = e.Device;
			return device != null && !device.IsVirtual
				&& device.KeyboardType == InputKeyboardType.Alphabetic
				&& (e.Source & InputSourceType.Gamepad) != InputSourceType.Gamepad;
		}

		/// <summary>
		/// Valores de FPS que ofrece Options &gt; Video: 30 y 60 siempre, y de 90 en adelante
		/// saltos de 30 solo si la pantalla tiene un modo de refresco que coincide; el máximo
		/// del panel se añade como última opción aunque no sea múltiplo de 30 (144, 165...).
		/// </summary>
		private int[] BuildSupportedFps()
		{
			var limits = new List<int> { 30, 60 };
			try
			{
				Display.Mode[]? modes = WindowManager?.DefaultDisplay?.GetSupportedModes();
				if (modes == null || modes.Length == 0)
				{
					return limits.ToArray();
				}
				float maxRefresh = 0f;
				foreach (Display.Mode mode in modes)
				{
					maxRefresh = Math.Max(maxRefresh, mode.RefreshRate);
				}
				int maxFps = (int)Math.Round(maxRefresh);
				for (int fps = 90; fps <= maxFps; fps += 30)
				{
					if (HasRefreshMode(modes, fps))
					{
						limits.Add(fps);
					}
				}
				if (maxFps > 60 && maxFps % 30 != 0 && HasRefreshMode(modes, maxFps))
				{
					limits.Add(maxFps);
				}
				limits.Sort();
			}
			catch (Exception e)
			{
				Log.Warn(LogTag, "FPS limits: " + e.Message);
			}
			return limits.ToArray();
		}

		private static bool HasRefreshMode(Display.Mode[] modes, int fps)
		{
			float tolerance = Math.Max(2.0f, fps * 0.02f);
			foreach (Display.Mode mode in modes)
			{
				if (Math.Abs(mode.RefreshRate - fps) <= tolerance)
				{
					return true;
				}
			}
			return false;
		}

		private static int NormalizeFps(int fps, int[] allowed)
		{
			if (allowed.Length == 0)
			{
				return 60;
			}
			int best = allowed[0];
			int bestDelta = Math.Abs(best - fps);
			foreach (int value in allowed)
			{
				if (value == fps)
				{
					return fps;
				}
				int delta = Math.Abs(value - fps);
				if (delta < bestDelta)
				{
					best = value;
					bestDelta = delta;
				}
			}
			return best;
		}

		/// <summary>
		/// Pide el modo de pantalla adecuado al límite de FPS: 30 y 60 usan el modo de 60 Hz
		/// (Celeste es liviano y el panel a más Hz solo gastaría más); de 90 en adelante usa el
		/// modo más cercano a esos FPS. Si no hay modo correspondiente, queda el actual.
		/// </summary>
		private void ApplyRefreshRate(int fps)
		{
			try
			{
				Display? display = WindowManager?.DefaultDisplay;
				Display.Mode[]? modes = display?.GetSupportedModes();
				if (modes == null || modes.Length == 0)
				{
					return;
				}
				float target = fps <= 60 ? 60f : fps;
				Display.Mode? best = null;
				float bestDelta = float.MaxValue;
				foreach (Display.Mode mode in modes)
				{
					float delta = Math.Abs(mode.RefreshRate - target);
					if (delta < bestDelta)
					{
						bestDelta = delta;
						best = mode;
					}
				}
				if (best == null)
				{
					return;
				}
				WindowManagerLayoutParams? attrs = Window?.Attributes;
				if (attrs != null && attrs.PreferredDisplayModeId != best.ModeId)
				{
					attrs.PreferredDisplayModeId = best.ModeId;
					Window!.Attributes = attrs;
					Log.Info(LogTag, $"Preferred display mode: {best.ModeId} ({best.RefreshRate:0.##} Hz) for {fps} FPS");
				}
			}
			catch (Exception e)
			{
				Log.Warn(LogTag, "Couldn't request the display mode: " + e.Message);
			}
		}

		private void UseCustomVulkanDriver()
		{
			VulkanDriver? custom = DriverStore.Current(this);
			if (custom == null)
			{
				Log.Warn(LogTag, "Custom Vulkan driver selected but missing; using Android's driver.");
				return;
			}
			string nativeDir = ApplicationInfo?.NativeLibraryDir ?? "";
			string loader = Path.Combine(nativeDir, "libceleste_vk.so");
			if (!File.Exists(loader))
			{
				Log.Warn(LogTag, "The custom Vulkan loader isn't in the APK; using Android's driver.");
				return;
			}
			try
			{
				VulkanLoader.Configure(custom.Directory, custom.Library, nativeDir);
				SDL3.SDL.SDL_SetHint("SDL_VULKAN_LIBRARY", loader);
				Log.Info(LogTag, $"Custom Vulkan driver: {custom.Name} ({custom.Library})");
			}
			catch (Exception e)
			{
				Log.Warn(LogTag, "Couldn't configure the custom Vulkan driver: " + e.Message);
			}
		}

		protected override void OnDestroy()
		{
			// Invalida el temporizador del atajo del control antes de que muera la Activity.
			comboToken++;
			// O AppContext vive mais que a Activity: sem isto, ele segura a Activity destruída.
			HostConfig.SoftwareKeyboard = null;
			HostConfig.SoftwareKeyboardVisible = null;
			HostConfig.FpsLimitChanged = null;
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

			// Driver gráfico:
			//   "OpenGL" força o driver GLES; vazio deixa o FNA escolher (SDL_GPU → Vulkan).
			//   "Custom" usa o pacote Vulkan importado pelo usuário (ex.: RADV Xclipse no S24 FE).
			string? driver = Intent?.GetStringExtra(ExtraDriver);
			if (driver == LauncherPrefs.DriverOpenGL)
			{
				SDL3.SDL.SDL_SetHint("FNA3D_FORCE_DRIVER", LauncherPrefs.DriverOpenGL);
			}
			else if (driver == LauncherPrefs.DriverCustom)
			{
				UseCustomVulkanDriver();
			}

			// Só paisagem, mas nos dois sentidos conforme o giro automático do sistema (issues #4
			// e #8 e controle virado para o outro lado). O FNA depois sobrescreve esta dica
			// incluindo Portrait, então quem fixa a orientação é o override de SetOrientationBis
			// (UserLandscape), que nunca permite retrato.
			SDL3.SDL.SDL_SetHint("SDL_ORIENTATIONS", "LandscapeLeft LandscapeRight");

			// Cultura invariante (issue #2): alguns pontos do jogo leem/escrevem números com a
			// cultura do sistema, e com o aparelho em árabe isso derruba o jogo na abertura. No PC o
			// jogo quase sempre roda em culturas com '.' decimal, então é o comportamento esperado.
			CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
			CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
			CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
			CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

			// Fast CPU: SDLThread en los núcleos de rendimiento (A720/X4) y FMOD/audio/GC/binder en
			// los pequeños (A520), para que no compitan por el núcleo del juego. Tiene que ser en este hilo.
			if (LauncherPrefs.FastCpu(this))
			{
				CpuThreads.Start();
			}

			try
			{
				if (GameInstaller.IsInstalled(this))
				{
					CelesteLauncher.Run(this, supportedFps);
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
