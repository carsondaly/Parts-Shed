using Microsoft.Extensions.DependencyInjection;
using ZXing.Net.Maui.Controls;

namespace FarmInventory.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder().UseMauiApp<InventoryApp>().UseBarcodeReader();
        builder.Services.AddSingleton<MobileInventory>();
        builder.Services.AddSingleton<InventoryPage>();
        return builder.Build();
    }
}

public sealed class InventoryApp : Application
{
    readonly InventoryPage page;

    public InventoryApp(InventoryPage page)
    {
        this.page = page;
        UserAppTheme = AppTheme.Light;
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new NavigationPage(page)
        {
            BarBackgroundColor = Color.FromArgb("#15372C"),
            BarTextColor = Colors.White
        });
}
