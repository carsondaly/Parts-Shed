#if ANDROID && !PARTS_SHED_STORE
using System.Runtime.InteropServices;
using FarmInventory.Shared;

namespace FarmInventory.Mobile;

public sealed partial class InventoryPage
{
    bool checkingAppUpdate;

    async Task CheckForMobileUpdateAsync(Page page, bool manual)
    {
        if (checkingAppUpdate) return;
        checkingAppUpdate = true;
        bool accepted = false;
        try
        {
            var asset = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => ReleaseUpdates.AndroidArm64Asset,
                Architecture.X64 => ReleaseUpdates.AndroidX64Asset,
                _ => throw new InvalidOperationException("GitHub updates are unavailable for this device architecture.")
            };
            var update = await ReleaseUpdates.FindAsync(AppInfo.Current.Version, asset);
            if (page.Navigation.NavigationStack.LastOrDefault() != page) return;
            if (update == ReleaseAsset.None)
            {
                if (manual) await page.DisplayAlertAsync("Parts Shed updates", "No newer Android release is available.", "OK");
                return;
            }
            accepted = await page.DisplayAlertAsync("Parts Shed update",
                $"Version {update.Version.ToString(3)} is available. Open the APK download? Android will handle the installation.",
                "Open download", "Later");
            if (accepted) await Browser.Default.OpenAsync(new Uri(update.Address), BrowserLaunchMode.External);
        }
        catch (Exception error)
        {
            if ((manual || accepted) && page.Navigation.NavigationStack.LastOrDefault() == page)
                await ErrorAsync(page, error);
        }
        finally { checkingAppUpdate = false; }
    }
}
#endif
