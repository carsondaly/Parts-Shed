using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace FarmInventory.Mobile;

[Activity(Theme = "@style/Maui.MainTheme", MainLauncher = true,
    WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation |
        ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public sealed class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (!OperatingSystem.IsAndroidVersionAtLeast(28) || Window is not { } window || window.Attributes is not { } attributes)
            return;
        attributes.LayoutInDisplayCutoutMode = OperatingSystem.IsAndroidVersionAtLeast(30)
            ? WindowManagerLayoutParams.LayoutInDisplayCutoutModeAlways
            : WindowManagerLayoutParams.LayoutInDisplayCutoutModeShortEdges;
        window.Attributes = attributes;
    }
}
