using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CelesteAndroid.Patcher
{
	/// <summary>
	/// Ajustes de audio para reducir el trabajo de FMOD en el hilo mezclador:
	/// - maxChannels de 1024 a 128 en Studio.System.initialize;
	/// - DSP buffer de 2048 muestras x 2 (mismo colchón total que 1024x4, menos bloques).
	/// Se inyecta en el IL de Celeste.Audio.Init antes de initialize (FMOD exige que
	/// setDSPBufferSize se llame antes de inicializar el sistema).
	/// </summary>
	public static class AudioTunePass
	{
		public const int MaxChannels = 128;
		public const int DspBufferLength = 2048;
		public const int DspBufferCount = 2;

		public static void Apply(ModuleDefinition module, Action<string> log)
		{
			TypeDefinition? audio = module.GetType("Celeste.Audio");
			MethodDefinition? init = audio?.Methods.FirstOrDefault(m => m.Name == "Init" && m.Parameters.Count == 0);
			if (init?.Body == null)
			{
				log("AudioTune: Celeste.Audio::Init não encontrado; nada a fazer.");
				return;
			}

			var ins = init.Body.Instructions;
			Instruction? getLow = ins.FirstOrDefault(i =>
				(i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call)
				&& i.Operand is MethodReference m
				&& m.Name == "getLowLevelSystem"
				&& m.DeclaringType.FullName == "FMOD.Studio.System");
			Instruction? before = getLow?.Previous;
			VariableDefinition? lowLevel = (before?.OpCode == OpCodes.Ldloca_S || before?.OpCode == OpCodes.Ldloca)
				? before.Operand as VariableDefinition
				: null;

			TypeDefinition? fmodSystem = module.GetType("FMOD.System");
			MethodDefinition? setBuffer = fmodSystem?.Methods.FirstOrDefault(m => m.Name == "setDSPBufferSize" && m.Parameters.Count == 2);
			if (getLow == null || lowLevel == null || setBuffer == null)
			{
				log("AudioTune: não achei getLowLevelSystem/setDSPBufferSize em Celeste.Audio::Init; áudio sem ajuste.");
			}
			else
			{
				Instruction anchor = getLow.Next ?? throw new InvalidOperationException("Celeste.Audio::Init sem instrução após getLowLevelSystem");
				Instruction ldloca = lowLevel.Index <= 255
					? Instruction.Create(OpCodes.Ldloca_S, lowLevel)
					: Instruction.Create(OpCodes.Ldloca, lowLevel);
				var injected = new List<Instruction>
				{
					ldloca,
					Instruction.Create(OpCodes.Ldc_I4, DspBufferLength),
					Instruction.Create(OpCodes.Ldc_I4, DspBufferCount),
					Instruction.Create(OpCodes.Call, module.ImportReference(setBuffer)),
					Instruction.Create(OpCodes.Pop),
				};
				int index = ins.IndexOf(anchor);
				foreach (Instruction inst in injected)
				{
					ins.Insert(index + 1, inst);
					index++;
				}
				log($"AudioTune: DSP buffer {DspBufferLength}x{DspBufferCount} antes de Studio.System.initialize");
			}

			// Studio.System.initialize(1024, ...) → 128 canais máximos.
			Instruction? initCall = ins.FirstOrDefault(i =>
				(i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call)
				&& i.Operand is MethodReference m
				&& m.Name == "initialize"
				&& m.DeclaringType.FullName == "FMOD.Studio.System");
			bool channelsChanged = false;
			if (initCall != null)
			{
				Instruction? cur = initCall.Previous;
				for (int k = 0; k < 8 && cur != null; k++, cur = cur.Previous)
				{
					if ((cur.OpCode == OpCodes.Ldc_I4 || cur.OpCode == OpCodes.Ldc_I4_S)
						&& cur.Operand is int value && value == 1024)
					{
						cur.Operand = MaxChannels;
						channelsChanged = true;
						break;
					}
				}
			}
			log(channelsChanged
				? $"AudioTune: Studio.System.initialize maxChannels 1024 → {MaxChannels}"
				: "AudioTune: constante 1024 de maxChannels não encontrada em Celeste.Audio::Init.");
		}
	}
}
