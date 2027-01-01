using Android.App;
using Android.Content;
using Android.Content.PM;

namespace CelesteAndroid
{
	internal static class DeviceKind
	{
		/// <summary>Android TV / Google TV: controle remoto e gamepad, sem tela de toque nem seletor de arquivos.</summary>
		public static bool IsTelevision(Context context) =>
			(context.GetSystemService(Context.UiModeService) as UiModeManager)?.CurrentModeType == Android.Content.Res.UiMode.TypeTelevision
			|| context.PackageManager!.HasSystemFeature(PackageManager.FeatureLeanback);
	}
}
