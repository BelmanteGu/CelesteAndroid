using System;
using System.Collections.Generic;
using System.Reflection;
using CelesteAndroid;
using MonoMod;

namespace Celeste
{
	/// <summary>
	/// Agrega la opción "FPS Limit" (30 / 60 / 120) en la sección de video del menú Options,
	/// justo antes de AUDIO. El menú lo arma MenuOptions.Create; el patch llama al original
	/// e inserta el ítem en la lista privada (TextMenu.items) después de inicializarlo con Add.
	/// </summary>
	[MonoModPatch("Celeste.MenuOptions")]
	internal static class patch_MenuOptions
	{
		private static extern TextMenu orig_Create(bool inGame, FMOD.Studio.EventInstance snapshot);

		private static TextMenu Create(bool inGame, FMOD.Studio.EventInstance snapshot)
		{
			TextMenu menu = orig_Create(inGame, snapshot);
			AddFpsLimit(menu);
			return menu;
		}

		private static void AddFpsLimit(TextMenu menu)
		{
			int current = FpsLimit.Current;
			var option = new TextMenu.Option<int>("FPS Limit");
			option.Add("30 FPS", 30, current == 30);
			option.Add("60 FPS", 60, current == 60);
			option.Add("120 FPS", 120, current == 120);
			option.Change(FpsLimit.Change);

			int audioIndex = FindAudioHeader(menu);
			menu.Add(option);
			if (audioIndex >= 0)
			{
				List<TextMenu.Item>? items = Items(menu);
				if (items != null)
				{
					items.Remove(option);
					items.Insert(Math.Min(audioIndex, items.Count), option);
				}
			}
			if (menu.Height > menu.ScrollableMinSize)
			{
				menu.Position.Y = menu.ScrollTargetY;
			}
		}

		private static int FindAudioHeader(TextMenu menu)
		{
			List<TextMenu.Item>? items = Items(menu);
			if (items == null)
			{
				return -1;
			}
			string title = Dialog.Clean("options_audio", null);
			for (int i = 0; i < items.Count; i++)
			{
				if (items[i] is TextMenu.SubHeader header && header.Title == title)
				{
					return i;
				}
			}
			return -1;
		}

		private static List<TextMenu.Item>? Items(TextMenu menu)
		{
			FieldInfo? field = typeof(TextMenu).GetField("items", BindingFlags.Instance | BindingFlags.NonPublic);
			return field?.GetValue(menu) as List<TextMenu.Item>;
		}
	}
}
