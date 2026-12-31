# Parts Shed for Android

The Android app connects to the mobile server bundled with the Primary Windows installer.

## What is available

- Search by part number, description, barcode, or bin. Filter parts by compatible equipment and open saved part links. Each result shows the on-hand count, the bin, the number of fitting machines, and a **Reorder** badge when stock is low.
- Open a part to see its stock, bin, barcode, and the equipment it fits. From there, **Use stock** starts a stock pull with that part already queued.
- Scan a barcode from the search bar or from a stock batch. The scanner shows a frame, a flashlight button, and **Type code** for a manual entry when the camera cannot read a label. Barcode lookup works against the cached inventory.
- Sync a read-only SQLite snapshot of parts, equipment, fitment, balances, and stock history. The app shows the snapshot time and server. A failed sync leaves the last successful copy in place.
- With an editor key and a server connection, add, edit, and remove active parts and equipment. A part must have zero stock before removal. Removed records are archived so historical movements remain available. Their identifiers stay reserved.
- Receive or use stock in batches, choose quantities, and assign usage to compatible equipment. Repeated scans add units. Receipts can register a new catalog part before adding it to a batch. A batch that exceeds available stock is rolled back in full.
- View Consumables and Stock History reports and print through Android's print dialog.

Android is the supported target. The iOS target still needs Mac/Xcode validation. Use a Viewer key for phones that only need lookup.

## Build and preview on Windows

1. Install Visual Studio with the **.NET Multi-platform App UI development** workload, or the .NET 10 SDK with the **maui-android** workload and Android SDK/JDK. Open **App/FarmInventory.Mobile.csproj** in Visual Studio and select an Android emulator or attached phone.
2. Update the Windows Primary installation by building and running the desktop setup bundle. Use the same SQL Server instance as the Windows app.
3. From the **Mobile** directory, run the emulator server script. Keep the terminal open.

    ```powershell
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-EmulatorServer.ps1 -EnableEditing
    ```

4. Run an Android **Debug** build. Open **Settings → Bind phone** on Windows, then use **Settings → Mobile pairing** in the emulator. To compile an APK from a configured terminal, run **dotnet build App/FarmInventory.Mobile.csproj -f net10.0-android**.
5. Test airplane mode after the first sync. Restarting the app or losing the connection leaves lookup available and requires a successful connection for server edits. Use a physical device and real labels to verify scanning.

Omit **-EnableEditing** to preview lookup only. The script generates new keys each time it starts.

## Bind with one QR code (server mode)

Server mode connects the phone to the server computer. Standalone mode uses the phone’s own inventory.

1. On the Windows server, run **Parts-Shed-Windows-Setup.exe** and select **Server**. Setup starts the mobile server and configures access on the local network.
2. In Windows Parts Shed, open **Settings → Bind phone**. The QR code appears automatically. Select **Allow this phone to change inventory** for editing access.
3. With Android on the same network, open **Settings → Mobile pairing** and scan. The app saves the verified connection and syncs.

Name each server after scanning so you can recognize its site. Pairing activates that server. Use **Active server** at the top of **Settings** to switch sites. Each site keeps its own saved inventory for offline lookup, and editing becomes available after a successful sync with that site's editing permissions.

To change a name, select the server and tap **Edit server nickname**. The nickname is saved on this phone.

## Standalone inventory

Open **Settings → Inventory mode → Standalone**. Add parts and equipment, scan barcodes, use or receive stock, and view reports without an internet connection. Standalone inventory starts empty and saves to a separate SQLite database on the phone. To return to your paired inventory, choose **Paired server** in Settings. Each mode reopens its own inventory.

The QR code includes the information required to authenticate the phone and verify the Windows host. Show it only to the intended user.

## GitHub APKs and updates

Use **Parts-Shed-Android-arm64.apk** on a 64-bit ARM phone or **Parts-Shed-Android-x64.apk** in an x64 emulator. The current GitHub APKs are signed testing builds. They check the latest GitHub release when opened and from **Settings → Check GitHub for updates**. If you accept an update, the app opens the matching APK download and Android handles installation.

For future store distribution, build Android with **-p:PartsShedDistributionChannel=store** to omit the GitHub update check. Store distribution will use the store's update mechanism. GitHub APKs use the existing testing signing key so they can update earlier testing builds. Android requires matching signing identities for an in-place update.

## Future targets

The Android project can include the iOS target with **-p:IncludeIos=true** on a Mac with the compatible Xcode and .NET MAUI iOS workloads. Plan to verify local-network permissions, scanning, signing, and print/export on actual iPhones.
