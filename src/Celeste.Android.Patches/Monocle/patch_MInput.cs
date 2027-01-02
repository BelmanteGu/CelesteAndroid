using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using MonoMod;

namespace CelesteAndroid
{
	/// <summary>
	/// Junta o estado de todos os controles conectados num estado lógico só.
	/// <para>
	/// O Celeste tem um jogador só e liga todos os controles ao mesmo índice de jogador
	/// (<c>Input.Gamepad</c>, que fica em 0). O FNA abre cada controle num slot livre (0..3) e
	/// cuida do hotplug, mas o jogo só lia o slot 0: um segundo controle conectado (ou reconectado)
	/// durante a partida era aberto noutro slot e ignorado.
	/// </para>
	/// <para>
	/// Aqui cada <c>MInput.GamePadData</c> carrega o estado combinado de todos os controles
	/// conectados, então qualquer controle controla o jogador, os menus e o resto do jogo sem que
	/// o jogo precise saber que existe mais de um. Combinar também o estado anterior mantém
	/// Pressed/Released corretos: soltar um botão num controle enquanto o outro ainda o segura não
	/// conta como ter soltado.
	/// </para>
	/// </summary>
	internal static class GamepadMerge
	{
		/// <summary>Estado combinado dos controles conectados (default quando nenhum está).</summary>
		public static GamePadState GetMergedState()
		{
			GamePadState merged = default;
			bool any = false;
			for (int i = 0; i < 4; i++)
			{
				GamePadState state = GamePad.GetState((PlayerIndex)i);
				if (!state.IsConnected)
				{
					continue;
				}
				merged = any ? Union(merged, state) : state;
				any = true;
			}
			return merged;
		}

		/// <summary>Algum controle está conectado, em qualquer slot.</summary>
		public static bool AnyAttached()
		{
			for (int i = 0; i < 4; i++)
			{
				if (GamePad.GetState((PlayerIndex)i).IsConnected)
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>Vibra os controles; o FNA ignora os slots vazios.</summary>
		public static void SetVibrationAll(float left, float right)
		{
			for (int i = 0; i < 4; i++)
			{
				GamePad.SetVibration((PlayerIndex)i, left, right);
			}
		}

		private static GamePadState Union(GamePadState a, GamePadState b)
		{
			// Analógicos: vence o mais deslocado (os valores já vêm sem a zona morta do FNA).
			Vector2 leftStick = b.ThumbSticks.Left.LengthSquared() > a.ThumbSticks.Left.LengthSquared()
				? b.ThumbSticks.Left
				: a.ThumbSticks.Left;
			Vector2 rightStick = b.ThumbSticks.Right.LengthSquared() > a.ThumbSticks.Right.LengthSquared()
				? b.ThumbSticks.Right
				: a.ThumbSticks.Right;

			// Gatilhos: o mais apertado.
			float leftTrigger = Math.Max(a.Triggers.Left, b.Triggers.Left);
			float rightTrigger = Math.Max(a.Triggers.Right, b.Triggers.Right);

			ButtonState up = Either(a.DPad.Up, b.DPad.Up);
			ButtonState down = Either(a.DPad.Down, b.DPad.Down);
			ButtonState left = Either(a.DPad.Left, b.DPad.Left);
			ButtonState right = Either(a.DPad.Right, b.DPad.Right);

			// Só os botões físicos: os "botões" derivados dos analógicos e dos gatilhos
			// (LeftThumbstickLeft, RightTrigger...) são recalculados pelo construtor de
			// GamePadState a partir dos eixos combinados.
			Buttons buttons = RealButtonsOf(a) | RealButtonsOf(b);

			return new GamePadState(
				new GamePadThumbSticks(leftStick, rightStick),
				new GamePadTriggers(leftTrigger, rightTrigger),
				new GamePadButtons(buttons),
				new GamePadDPad(up, down, left, right)
			);
		}

		private static ButtonState Either(ButtonState a, ButtonState b)
		{
			return a == ButtonState.Pressed || b == ButtonState.Pressed
				? ButtonState.Pressed
				: ButtonState.Released;
		}

		private static Buttons RealButtonsOf(GamePadState state)
		{
			Buttons result = 0;
			if (state.IsButtonDown(Buttons.A)) result |= Buttons.A;
			if (state.IsButtonDown(Buttons.B)) result |= Buttons.B;
			if (state.IsButtonDown(Buttons.X)) result |= Buttons.X;
			if (state.IsButtonDown(Buttons.Y)) result |= Buttons.Y;
			if (state.IsButtonDown(Buttons.Start)) result |= Buttons.Start;
			if (state.IsButtonDown(Buttons.Back)) result |= Buttons.Back;
			if (state.IsButtonDown(Buttons.LeftStick)) result |= Buttons.LeftStick;
			if (state.IsButtonDown(Buttons.RightStick)) result |= Buttons.RightStick;
			if (state.IsButtonDown(Buttons.LeftShoulder)) result |= Buttons.LeftShoulder;
			if (state.IsButtonDown(Buttons.RightShoulder)) result |= Buttons.RightShoulder;
			if (state.IsButtonDown(Buttons.BigButton)) result |= Buttons.BigButton;
			if (state.IsButtonDown(Buttons.DPadUp)) result |= Buttons.DPadUp;
			if (state.IsButtonDown(Buttons.DPadDown)) result |= Buttons.DPadDown;
			if (state.IsButtonDown(Buttons.DPadLeft)) result |= Buttons.DPadLeft;
			if (state.IsButtonDown(Buttons.DPadRight)) result |= Buttons.DPadRight;
			if (state.IsButtonDown(Buttons.Misc1EXT)) result |= Buttons.Misc1EXT;
			if (state.IsButtonDown(Buttons.Paddle1EXT)) result |= Buttons.Paddle1EXT;
			if (state.IsButtonDown(Buttons.Paddle2EXT)) result |= Buttons.Paddle2EXT;
			if (state.IsButtonDown(Buttons.Paddle3EXT)) result |= Buttons.Paddle3EXT;
			if (state.IsButtonDown(Buttons.Paddle4EXT)) result |= Buttons.Paddle4EXT;
			if (state.IsButtonDown(Buttons.TouchPadEXT)) result |= Buttons.TouchPadEXT;
			return result;
		}
	}
}

namespace Monocle
{
	/// <summary>
	/// Ver <see cref="CelesteAndroid.GamepadMerge"/>: cada slot de <c>MInput.GamePads</c> passa a
	/// carregar o estado combinado de todos os controles conectados. É o ponto único por onde o
	/// jogo lê o controle — Binding, menus, tela de reconexão, remapeamento de botões e o rumble
	/// passam todos por <c>MInput.GamePads[i]</c>.
	/// </summary>
	[MonoModPatch("Monocle.MInput/GamePadData")]
	public class patch_GamePadData
	{
		// Representantes dos campos do tipo original: [MonoModIgnore] impede que sejam acrescentados
		// de novo; as referências nos métodos abaixo são religadas para os campos de
		// MInput.GamePadData ao aplicar o patch.
		[MonoModIgnore] public GamePadState PreviousState = default;
		[MonoModIgnore] public GamePadState CurrentState = default;
		[MonoModIgnore] public bool Attached;
		[MonoModIgnore] private float rumbleStrength;
		[MonoModIgnore] private float rumbleTime;

		[MonoModReplace]
		public void Update()
		{
			PreviousState = CurrentState;
			CurrentState = CelesteAndroid.GamepadMerge.GetMergedState();
			if (!Attached && CurrentState.IsConnected)
			{
				MInput.IsControllerFocused = true;
			}
			Attached = CurrentState.IsConnected;
			if (rumbleTime > 0f)
			{
				rumbleTime -= Engine.DeltaTime;
				if (rumbleTime <= 0f)
				{
					CelesteAndroid.GamepadMerge.SetVibrationAll(0f, 0f);
				}
			}
		}

		[MonoModReplace]
		public void UpdateNull()
		{
			PreviousState = CurrentState;
			CurrentState = default;
			Attached = CelesteAndroid.GamepadMerge.AnyAttached();
			if (rumbleTime > 0f)
			{
				rumbleTime -= Engine.DeltaTime;
			}
			CelesteAndroid.GamepadMerge.SetVibrationAll(0f, 0f);
		}

		[MonoModReplace]
		public void Rumble(float strength, float time)
		{
			if (rumbleTime <= 0f || strength > rumbleStrength || (strength == rumbleStrength && time > rumbleTime))
			{
				CelesteAndroid.GamepadMerge.SetVibrationAll(strength, strength);
				rumbleStrength = strength;
				rumbleTime = time;
			}
		}

		[MonoModReplace]
		public void StopRumble()
		{
			CelesteAndroid.GamepadMerge.SetVibrationAll(0f, 0f);
			rumbleTime = 0f;
		}
	}
}
