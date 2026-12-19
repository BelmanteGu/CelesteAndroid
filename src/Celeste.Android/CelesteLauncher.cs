using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Android.Content;
using Build = Android.OS.Build;
using BuildVersionCodes = Android.OS.BuildVersionCodes;
using Android.Runtime;
using Android.Util;
using Android.Views;

namespace CelesteAndroid
{
	/// <summary>
	/// Carrega o Celeste.dll patcheado e chama o Main original, com o mesmo contrato do host desktop.
	/// </summary>
	public static class CelesteLauncher
	{
		private static Assembly? gameAssembly;
		private static bool audioSuspended;

		/// <summary>
		/// Suspende el mixer de FMOD cuando la app pasa a segundo plano (Home, pantalla apagada,
		/// otra app) y lo reanuda al volver. Sin esto FMOD sigue tocando la música aunque el
		/// juego esté pausado por SDL. El sistema de FMOD vive dentro de Celeste.Audio (assembly
		/// cargada en runtime), por eso la llamada se hace por reflexión.
		/// </summary>
		public static void SetAudioSuspended(bool suspend)
		{
			if (suspend == audioSuspended)
			{
				return;
			}
			try
			{
				object? studio = gameAssembly?.GetType("Celeste.Audio")
					?.GetField("system", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
					?.GetValue(null);
				if (studio == null)
				{
					return;
				}
				MethodInfo? getLowLevel = studio.GetType().GetMethod("getLowLevelSystem", BindingFlags.Instance | BindingFlags.Public);
				if (getLowLevel == null)
				{
					return;
				}
				object?[] lowLevelArgs = { null };
				getLowLevel.Invoke(studio, lowLevelArgs);
				object? lowLevel = lowLevelArgs[0];
				if (lowLevel == null)
				{
					return;
				}
				string method = suspend ? "mixerSuspend" : "mixerResume";
				lowLevel.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public)?.Invoke(lowLevel, null);
				audioSuspended = suspend;
			}
			catch (Exception e)
			{
				Log.Warn(GameActivity.LogTag, "Não foi possível " + (suspend ? "suspender" : "retomar") + " o áudio: " + e.Message);
			}
		}

		public static void Run(Context context, int[]? fpsLimits = null)
		{
			string gameDir = GameInstaller.GameDir(context);
			Log.Info(GameActivity.LogTag, $"Iniciando Celeste de {gameDir}");

			// Ver CelesteAndroid.HostConfig (compilado de src/Shared/HostConfig.cs).
			bool touch = LauncherPrefs.TouchControls(context);
			float aspect = LauncherPrefs.Widescreen(context) ? ScreenAspect(context) : 0f;
			HostConfig.Publish(
				"Android",
				GameInstaller.UserDir(context),
				GameInstaller.BackgroundPng(context),
				touch,
				LauncherPrefs.TouchLayout(context),
				aspect,
				LauncherPrefs.FpsLimit(context),
				fpsLimits
			);
			Log.Info(GameActivity.LogTag, $"Controles de toque: {(touch ? "ligados" : "desligados")}, widescreen: {(aspect > 0f ? aspect.ToString("0.000") : "desligado")}");

			// O FNA resolve o Content relativo ao diretório de trabalho no Android.
			AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", gameDir + Path.DirectorySeparatorChar);
			Environment.CurrentDirectory = gameDir;

			Assembly celeste = AssemblyLoadContext.Default.LoadFromAssemblyPath(GameInstaller.PatchedDll(context));
			gameAssembly = celeste;

			// Engine.AssemblyDirectory vem de Assembly.Location, que não aponta para o jogo.
			celeste.GetType("Monocle.Engine", throwOnError: true)!
				.GetField("AssemblyDirectory", BindingFlags.NonPublic | BindingFlags.Static)!
				.SetValue(null, gameDir);

			MethodInfo main = celeste.GetType("Celeste.Celeste", throwOnError: true)!
				.GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!;
			main.Invoke(null, new object[] { Array.Empty<string>() });
		}

		/// <summary>
		/// Proporção da tela em paisagem (lado maior / menor), para o widescreen. O jogo roda em tela
		/// cheia imersiva, então vale a área inteira da janela (inclusive o recorte da câmera).
		/// </summary>
		private static float ScreenAspect(Context context)
		{
			try
			{
				int w, h;
				IWindowManager? wm = context.GetSystemService(Context.WindowService).JavaCast<IWindowManager>();
				if (Build.VERSION.SdkInt >= BuildVersionCodes.R && wm?.CurrentWindowMetrics is WindowMetrics metrics)
				{
					w = metrics.Bounds.Width();
					h = metrics.Bounds.Height();
				}
				else
				{
					DisplayMetrics real = new();
#pragma warning disable CA1422 // Android 8-10: não há WindowMetrics.
					wm?.DefaultDisplay?.GetRealMetrics(real);
#pragma warning restore CA1422
					w = real.WidthPixels;
					h = real.HeightPixels;
				}
				float longSide = Math.Max(w, h);
				float shortSide = Math.Min(w, h);
				return shortSide > 0 ? longSide / shortSide : 0f;
			}
			catch (Exception e)
			{
				Log.Warn(GameActivity.LogTag, "widescreen: sem medida da tela: " + e.Message);
				return 0f;
			}
		}
	}
}
