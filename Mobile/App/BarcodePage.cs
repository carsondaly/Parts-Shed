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
                throw new InvalidOperationException("No camera is available. Enter the barcode in the search field.");
            if (await Permissions.RequestAsync<Permissions.Camera>() != PermissionStatus.Granted)
                throw new InvalidOperationException("Allow camera access in device settings to scan barcodes.");
            var scanner = new BarcodePage();
            await owner.Navigation.PushAsync(scanner);
            return await scanner.Result;
        }
        catch (Exception error) { await ErrorAsync(owner, error); return null; }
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
        var hint = new Label { Text = "Center the barcode in the camera view", TextColor = Colors.White, Margin = new Thickness(16), HorizontalTextAlignment = TextAlignment.Center };
        var torch = new Button { Text = "Toggle flashlight", Margin = new Thickness(16, 0, 16, 16) };
        torch.Clicked += (_, _) => camera.IsTorchOn = !camera.IsTorchOn;
        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(hint);
        layout.Add(camera, 0, 1);
        layout.Add(torch, 0, 2);
        Content = layout;
        camera.BarcodesDetected += Detected;
    }

    protected override void OnAppearing() { base.OnAppearing(); camera.IsDetecting = true; }

    protected override void OnDisappearing()
    {
        camera.IsDetecting = false;
        camera.BarcodesDetected -= Detected;
        if (Interlocked.Exchange(ref finished, 1) == 0) completion.TrySetResult(null);
        base.OnDisappearing();
    }

    void Detected(object? sender, BarcodeDetectionEventArgs args)
    {
        var value = args.Results.FirstOrDefault()?.Value?.Trim();
        if (string.IsNullOrEmpty(value) || Interlocked.Exchange(ref finished, 1) != 0) return;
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
