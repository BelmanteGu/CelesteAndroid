using System;
using Android.Content;
using Android.Graphics;
using Android.Views;

namespace CelesteAndroid
{
	/// <summary>
	/// Editor da posição dos controles de toque: mostra a área 16:9 do jogo e deixa arrastar cada
	/// controle. Guarda as posições normalizadas (0..1) dessa área — o mesmo espaço que o
	/// TouchControls usa para desenhar — então o resultado vale para qualquer tela.
	/// </summary>
	internal sealed class TouchLayoutEditor : View
	{
		private const int Stick = (int)TouchControl.Stick;
		private const int Jump = (int)TouchControl.Jump;
		private const int Dash = (int)TouchControl.Dash;
		private const int Grab = (int)TouchControl.Grab;
		private const int Pause = (int)TouchControl.Pause;
		private const int Journal = (int)TouchControl.Journal;
		private const int Retry = (int)TouchControl.Retry;
		private const int Keyboard = (int)TouchControl.Keyboard;

		private readonly float[] x = new float[TouchLayoutSpec.Count];
		private readonly float[] y = new float[TouchLayoutSpec.Count];
		private readonly float[] size = new float[TouchLayoutSpec.Count];
		private readonly RectF game = new();
		private readonly Paint background;
		private readonly Paint ring;
		private readonly Paint fill;
		private readonly Paint accent;
		private readonly Paint selected;
		private readonly Paint ink;

		private float scale = 1f;
		private int dragging = -1;

		public TouchLayoutEditor(Context context, TouchLayoutSpec spec) : base(context)
		{
			background = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(255, 24, 17, 44) };
			ring = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(230, 255, 255, 255) };
			ring.SetStyle(Paint.Style.Stroke);
			fill = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(230, 255, 255, 255) };
			accent = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(255, 242, 184, 216) };
			accent.SetStyle(Paint.Style.Stroke);
			selected = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(255, 242, 184, 216) };
			ink = new Paint(PaintFlags.AntiAlias) { Color = Color.Argb(255, 18, 12, 34) };
			ink.TextAlign = Paint.Align.Center;
			ink.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Bold));
			Apply(spec);
		}

		/// <summary>Multiplicador global de tamanho (o launcher expõe isso como "A-"/"A+").</summary>
		public float Scale
		{
			get => scale;
			set
			{
				scale = Math.Clamp(value, 0.6f, 1.6f);
				Invalidate();
			}
		}

		/// <summary>Layout atual, no formato que o jogo entende (Spec: "Layout" colidiria com View.Layout).</summary>
		public TouchLayoutSpec Spec => new(BuildSpecs(), scale);

		public void Apply(TouchLayoutSpec spec)
		{
			for (int i = 0; i < TouchLayoutSpec.Count; i++)
			{
				TouchControlSpec control = spec[i];
				x[i] = control.X;
				y[i] = control.Y;
				size[i] = control.Size;
			}
			scale = spec.Scale;
			Invalidate();
		}

		/// <summary>Volta para o layout de fábrica.</summary>
		public void Reset() => Apply(TouchLayoutSpec.Default);

		/// <summary>Espelha na horizontal (esquerdino).</summary>
		public void Mirror()
		{
			for (int i = 0; i < TouchLayoutSpec.Count; i++)
			{
				x[i] = 1f - x[i];
			}
			Invalidate();
		}

		private TouchControlSpec[] BuildSpecs()
		{
			var values = new TouchControlSpec[TouchLayoutSpec.Count];
			for (int i = 0; i < TouchLayoutSpec.Count; i++)
			{
				values[i] = new TouchControlSpec(x[i], y[i], size[i]);
			}
			return values;
		}

		/// <summary>
		/// Área do jogo dentro da view, com uma folga: é o que o jogo ocupa no aparelho — 16:9, ou a
		/// tela toda com o widescreen ligado.
		/// </summary>
		private void UpdateGameRect()
		{
			float padding = 10f * (Resources?.DisplayMetrics?.Density ?? 1f);
			float availableWidth = MathF.Max(1f, Width - padding * 2f);
			float availableHeight = MathF.Max(1f, Height - padding * 2f);
			float aspect = Context != null && LauncherPrefs.Widescreen(Context)
				? MathF.Max(16f / 9f, availableWidth / availableHeight)
				: 16f / 9f;
			float width = MathF.Min(availableWidth, availableHeight * aspect);
			float height = width / aspect;
			if (height > availableHeight)
			{
				height = availableHeight;
				width = height * aspect;
			}
			float centerX = Width / 2f;
			float centerY = Height / 2f;
			game.Set(centerX - width / 2f, centerY - height / 2f, centerX + width / 2f, centerY + height / 2f);
		}

		protected override void OnDraw(Canvas? canvas)
		{
			base.OnDraw(canvas!);
			if (canvas == null || Width <= 0 || Height <= 0)
			{
				return;
			}
			UpdateGameRect();
			canvas.DrawRect(game.Left, game.Top, game.Right, game.Bottom, background);

			float density = Resources?.DisplayMetrics?.Density ?? 1f;

			// Manche: anel + bolinha, para o formato ser reconhecível sem legenda.
			Vector2Like stick = Center(Stick);
			float stickRadius = Radius(Stick);
			ring.StrokeWidth = MathF.Max(2f, 3f * density);
			canvas.DrawCircle(stick.X, stick.Y, stickRadius, dragging == Stick ? accent : ring);
			canvas.DrawCircle(stick.X, stick.Y, stickRadius * 0.41f, fill);

			DrawButton(canvas, Jump, "A", Color.Rgb(92, 216, 125));
			DrawButton(canvas, Dash, "X", Color.Rgb(84, 166, 255));
			DrawButton(canvas, Grab, "RT", Color.Rgb(255, 176, 80));
			DrawPause(canvas);
			DrawButton(canvas, Journal, "≡", Color.Rgb(196, 170, 255));
			DrawButton(canvas, Retry, "RB", Color.Rgb(242, 184, 216));
			DrawKeyboard(canvas);
		}

		private void DrawButton(Canvas canvas, int index, string label, Color accent)
		{
			Vector2Like center = Center(index);
			float radius = Radius(index);
			bool active = dragging == index;
			float stroke = MathF.Max(2f, radius * 0.16f);
			ring.Color = accent;
			ring.StrokeWidth = stroke;
			canvas.DrawCircle(center.X, center.Y, MathF.Max(1f, radius - stroke / 2f), ring);
			selected.Color = accent;
			fill.Color = Color.Argb(210, 18, 12, 34);
			canvas.DrawCircle(center.X, center.Y, MathF.Max(1f, radius - stroke), active ? selected : fill);
			ink.Color = active ? Color.Argb(255, 18, 12, 34) : Color.Argb(245, 255, 255, 255);
			// O texto acompanha o raio: os botões menores (pausa, T, R) não caberiam com um tamanho fixo.
			ink.TextSize = radius * (label.Length > 1 ? 0.80f : 1.10f);
			canvas.DrawText(label, center.X, center.Y - (ink.Descent() + ink.Ascent()) / 2f, ink);
		}

		/// <summary>Teclado: grade 3x2 + barra de espaço (o glifo antigo parecia um rosto).</summary>
		private void DrawKeyboard(Canvas canvas)
		{
			Vector2Like center = Center(Keyboard);
			float radius = Radius(Keyboard);
			float stroke = MathF.Max(2f, radius * 0.16f);
			ring.Color = Color.Rgb(210, 220, 235);
			ring.StrokeWidth = stroke;
			canvas.DrawCircle(center.X, center.Y, MathF.Max(1f, radius - stroke / 2f), ring);
			fill.Color = Color.Argb(210, 18, 12, 34);
			canvas.DrawCircle(center.X, center.Y, MathF.Max(1f, radius - stroke), fill);

			ink.Color = Color.Argb(245, 255, 255, 255);
			float key = MathF.Max(1f, radius * 0.18f);
			float gap = MathF.Max(1f, radius * 0.08f);
			float barHeight = MathF.Max(1f, radius * 0.14f);
			float boardWidth = 3f * key + 2f * gap;
			float boardHeight = 2f * key + 3f * gap + barHeight;
			float x0 = center.X - boardWidth / 2f;
			float y0 = center.Y - boardHeight / 2f;
			for (int row = 0; row < 2; row++)
			{
				for (int col = 0; col < 3; col++)
				{
					float x = x0 + col * (key + gap);
					float y = y0 + row * (key + gap);
					canvas.DrawRect(x, y, x + key, y + key, ink);
				}
			}
			float barY = y0 + 2f * (key + gap);
			canvas.DrawRect(x0, barY, x0 + boardWidth, barY + barHeight, ink);
		}

		private void DrawPause(Canvas canvas)
		{
			Vector2Like center = Center(Pause);
			float radius = Radius(Pause);
			float stroke = MathF.Max(2f, radius * 0.16f);
			ring.Color = Color.Rgb(242, 184, 216);
			ring.StrokeWidth = stroke;
			canvas.DrawCircle(center.X, center.Y, MathF.Max(1f, radius - stroke / 2f), ring);
			selected.Color = Color.Rgb(242, 184, 216);
			fill.Color = Color.Argb(210, 18, 12, 34);
			canvas.DrawCircle(center.X, center.Y, MathF.Max(1f, radius - stroke), dragging == Pause ? selected : fill);
			ink.Color = dragging == Pause ? Color.Argb(255, 18, 12, 34) : Color.Argb(245, 255, 255, 255);
			float bar = radius * 0.20f;
			canvas.DrawRect(center.X - bar * 1.7f, center.Y - bar * 1.8f, center.X - bar * 0.7f, center.Y + bar * 1.8f, ink);
			canvas.DrawRect(center.X + bar * 0.7f, center.Y - bar * 1.8f, center.X + bar * 1.7f, center.Y + bar * 1.8f, ink);
		}

		private Vector2Like Center(int index) => new(game.Left + x[index] * game.Width(), game.Top + y[index] * game.Height());

		private float Radius(int index) => size[index] * game.Height() * scale;

		public override bool OnTouchEvent(MotionEvent? e)
		{
			if (e == null || e.Action == MotionEventActions.Cancel)
			{
				dragging = -1;
				return true;
			}
			if (Width <= 0 || Height <= 0)
			{
				return true;
			}
			UpdateGameRect();

			switch (e.Action)
			{
				case MotionEventActions.Down:
					dragging = FindControl(e.GetX(), e.GetY());
					Invalidate();
					return true;

				case MotionEventActions.Move:
					if (dragging >= 0)
					{
						MoveControl(dragging, e.GetX(), e.GetY());
						Invalidate();
					}
					return true;

				case MotionEventActions.Up:
					dragging = -1;
					Invalidate();
					return true;
			}
			return base.OnTouchEvent(e);
		}

		private int FindControl(float touchX, float touchY)
		{
			int found = -1;
			float best = float.MaxValue;
			float minReach = game.Height() * 0.12f;
			for (int i = 0; i < TouchLayoutSpec.Count; i++)
			{
				Vector2Like center = Center(i);
				float distance = MathF.Sqrt((touchX - center.X) * (touchX - center.X) + (touchY - center.Y) * (touchY - center.Y));
				float reach = MathF.Max(Radius(i) * 1.6f, minReach);
				if (distance <= reach && distance < best)
				{
					found = i;
					best = distance;
				}
			}
			return found;
		}

		private void MoveControl(int index, float touchX, float touchY)
		{
			float radius = Radius(index);
			float marginX = game.Width() > 0f ? radius / game.Width() : 0f;
			float marginY = game.Height() > 0f ? radius / game.Height() : 0f;
			x[index] = Math.Clamp((touchX - game.Left) / game.Width(), marginX, 1f - marginX);
			y[index] = Math.Clamp((touchY - game.Top) / game.Height(), marginY, 1f - marginY);
		}

		/// <summary>Par de floats: evita depender de tipos do FNA dentro do app.</summary>
		private readonly struct Vector2Like
		{
			public readonly float X;
			public readonly float Y;

			public Vector2Like(float x, float y)
			{
				X = x;
				Y = y;
			}
		}
	}
}
