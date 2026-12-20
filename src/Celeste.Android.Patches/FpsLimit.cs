using System;
using Monocle;

namespace CelesteAndroid
{
	/// <summary>
	/// Límite de FPS elegido en el menú Options de Celeste. Los valores disponibles los decide
	/// el host según los modos de pantalla del dispositivo y llegan por HostConfig.FpsLimits.
	/// El valor queda en SharedPreferences; al cambiarlo en el menú se aplica al instante en
	/// FNA (TargetElapsedTime) y se avisa al host para guardarlo y ajustar la pantalla.
	/// </summary>
	public static class FpsLimit
	{
		public static int[] Allowed => HostConfig.FpsLimits;

		public static int Normalize(int fps)
		{
			int[] allowed = HostConfig.FpsLimits;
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

		public static int Current => Normalize(HostConfig.FpsLimit);

		public static void Apply(int fps)
		{
			fps = Normalize(fps);
			Engine? engine = Engine.Instance;
			if (engine == null)
			{
				return;
			}
			// Celeste es fixed timestep: cambiar TargetElapsedTime cambia cuántos updates/draws
			// por segundo corre FNA. Resetear el acumulador evita una ráfaga de updates al cambiar.
			engine.IsFixedTimeStep = true;
			engine.TargetElapsedTime = TimeSpan.FromSeconds(1.0 / fps);
			engine.ResetElapsedTime();
		}

		public static void Change(int fps)
		{
			fps = Normalize(fps);
			// El menú se recrea cada vez que se abre y lee HostConfig.FpsLimit; sin actualizar
			// aquí, al reabrir Options mostraba el valor viejo (60) aunque el juego ya corriera a 30.
			HostConfig.SetFpsLimit(fps);
			Apply(fps);
			HostConfig.FpsLimitChanged?.Invoke(fps);
		}
	}
}
