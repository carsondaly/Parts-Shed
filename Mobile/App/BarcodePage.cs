using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;

namespace FarmInventory.Mobile;

public sealed partial class InventoryPage
{
    static async Task<string?> ScanAsync(Page owner)
    {
        try
        {
            if (!ZXing.Net.Maui.BarcodeScanning.IsSupported)
                return await TypeCodeAsync(owner, "No camera is available on this device. Type the part number or barcode.");
            if (await Permissions.RequestAsync<Permissions.Camera>() != PermissionStatus.Granted)
                return await TypeCodeAsync(owner, "Camera access is blocked. Allow camera access in device settings, or type the code now.");
            var scanner = new BarcodePage();
            await owner.Navigation.PushAsync(scanner);
            return await scanner.Result;
        }
        catch (Exception error) { await ErrorAsync(owner, error); return null; }
    }

    internal static async Task<string?> TypeCodeAsync(Page owner, string message)
    {
        var code = await owner.DisplayPromptAsync("Type code", message, "Use code", "Cancel", "Part number or barcode", 2048);
        return string.IsNullOrWhiteSpace(code) ? null : code.Trim();
    }
}

sealed class BarcodePage : ContentPage
{
    readonly CameraBarcodeReaderView camera = new()
    {
        Options = new BarcodeReaderOptions { Formats = BarcodeFormats.OneDimensional | BarcodeFormats.TwoDimensional, AutoRotate = true, Multiple = false }
    };
    readonly TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int finished;
    public Task<string?> Result => completion.Task;

    public BarcodePage()
    {
        Title = "Scan barcode";
        SafeAreaEdges = SafeAreaEdges.All;
        BackgroundColor = Colors.Black;
        var hint = new Label
        {
            Text = "Point the camera at the barcode",
            TextColor = Colors.White, FontSize = 16, FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(16, 14, 16, 10), HorizontalTextAlignment = TextAlignment.Center
        };
        var frame = new Border
        {
            WidthRequest = 260, HeightRequest = 160,
            Stroke = Colors.White, StrokeThickness = 3,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };
        var torch = new Button
        {
            Text = "Flashlight on", Margin = new Thickness(16, 0, 8, 16),
            BackgroundColor = Color.FromArgb("#33FFFFFF"), TextColor = Colors.White,
            CornerRadius = 12, MinimumHeightRequest = 46
        };
        torch.Clicked += (_, _) =>
        {
            camera.IsTorchOn = !camera.IsTorchOn;
            torch.Text = camera.IsTorchOn ? "Flashlight off" : "Flashlight on";
        };
        var type = new Button
        {
            Text = "Type code", Margin = new Thickness(8, 0, 16, 16),
            BackgroundColor = Color.FromArgb("#14523E"), TextColor = Colors.White,
            CornerRadius = 12, MinimumHeightRequest = 46
        };
        type.Clicked += async (_, _) =>
        {
            var code = await InventoryPage.TypeCodeAsync(this, "Enter the part number or barcode.");
            if (code is not null) Finish(code);
        };
        var buttons = new Grid { ColumnSpacing = 0,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) } };
        buttons.Add(torch, 0);
        buttons.Add(type, 1);
        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(hint);
        layout.Add(camera, 0, 1);
        layout.Add(frame, 0, 1);
        layout.Add(buttons, 0, 2);
        Content = InventoryPage.SubPageFrame(this, layout);
        camera.BarcodesDetected += Detected;
    }

    protected override void OnAppearing() { base.OnAppearing(); camera.IsDetecting = true; }

    protected override void OnDisappearing()
    {
        camera.IsDetecting = false;
        if (!Navigation.NavigationStack.Contains(this) && Interlocked.Exchange(ref finished, 1) == 0)
            completion.TrySetResult(null);
        base.OnDisappearing();
    }

    void Detected(object? sender, BarcodeDetectionEventArgs args)
    {
        var value = args.Results.FirstOrDefault()?.Value?.Trim();
        if (!string.IsNullOrEmpty(value)) Finish(value);
    }

    void Finish(string value)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            camera.IsDetecting = false;
            try
            {
                if (Navigation.NavigationStack.LastOrDefault() == this) await Navigation.PopAsync();
                completion.TrySetResult(value);
            }
            catch (Exception error) { completion.TrySetException(error); }
        });
    }
}
