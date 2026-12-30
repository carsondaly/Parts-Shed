# Parts Shed for Android

The Android app uses the Windows inventory through the Farm Inventory API. Install the current Primary desktop bundle first to update the database and the Windows catalog screens.

## What is available

- Search by part number, description, barcode, or bin. Filter parts by compatible equipment and open saved part links. Each result shows the on-hand count, the bin, the number of fitting machines, and a **Reorder** badge when stock is low.
- Open a part to see its stock, bin, barcode, and the equipment it fits. From there, **Use stock** starts a stock pull with that part already queued.
- Scan a barcode from the search bar or from a stock batch. The scanner shows a frame, a flashlight button, and **Type code** for a manual entry when the camera cannot read a label. Barcode lookup works against the cached inventory.
- Sync a read-only SQLite snapshot of parts, equipment, fitment, balances, and stock history. The app shows the snapshot time and server. A failed sync leaves the last successful copy in place.
- With an editor key and a server connection, add, edit, and remove active parts and equipment. A part must have zero stock before removal. Removed records are archived so historical movements remain available. Their identifiers stay reserved.
- Receive or use stock in batches, choose quantities, and assign usage to compatible equipment. Repeated scans add units. Receipts can register a new catalog part before adding it to a batch. A batch that exceeds available stock is rolled back in full.
- View Consumables and Stock History reports and print through Android's print dialog.

Android is the supported target for this first build. The shared records and MAUI pages are structured for an iOS target, which still needs Mac/Xcode validation. Standalone editing, backup and restore, and mobile app distribution and updates remain future work. Use a Viewer key for phones that only need lookup.

## Build and preview on Windows

1. Install Visual Studio with the **.NET Multi-platform App UI development** workload, or the .NET 10 SDK with the **maui-android** workload and Android SDK/JDK. Open **App/FarmInventory.Mobile.csproj** in Visual Studio and select an Android emulator or attached phone.
2. Update the Windows Primary installation by building and running the desktop setup bundle. Use the same SQL Server instance as the Windows app.
3. From the **Mobile** directory, run the emulator server script. Keep the terminal open.

    ```powershell
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-EmulatorServer.ps1 -EnableEditing
    ```

4. Run an Android **Debug** build. In its **Settings**, enter **http://10.0.2.2:5086** and one of the keys, then choose **Save and sync**. Visual Studio can launch the emulator. To compile an APK from a configured terminal, run **dotnet build App/FarmInventory.Mobile.csproj -f net10.0-android**.
5. Test airplane mode after the first sync. Restarting the app or losing the connection leaves lookup available and requires a successful connection for server edits. Use a physical device and real labels to verify scanning.

Omit **-EnableEditing** to preview lookup only. The script generates new keys each time it starts.

## Bind with one QR code (server mode)

Server mode connects the phone to the server computer. Standalone mode, planned for a later build, does not use a QR code.

1. Start the inventory API on the server computer. In the Windows Primary app, open **Settings → Bind phone**. The page finds the running server, shows the address and keys, and draws one QR code. Keep **Allow the phone to change parts and stock** checked if the phone needs editing; clear it for lookup only.
2. If the page says **No running server found**, click **Load running server** again after the API starts, or type the API address, access key, and optional editing key, then click **Show QR code**. For automatic loading, start the API with **Inventory__PairingAddress** set to its reachable HTTPS address.
3. In Android, open **Settings → Bind with QR code**. Scan the desktop code. The app saves the connection and syncs by itself. No other steps are needed.
4. If a phone cannot scan the screen, click **Copy code** on the computer, copy the text to the phone, then tap **Settings → Paste pairing code** in the app.

The QR contains the server address and, when allowed, both the lookup and editing keys. Show it only to the intended user. The emulator launcher supplies a loopback test address. For a physical phone, use the HTTPS LAN address described below. A Windows LAN API can publish its current keys to the desktop app by setting **Inventory__PairingAddress** to its reachable HTTPS URL before startup.

For a command-line-only installation, use the .NET 10 SDK from the **Mobile** directory. Install the workload with **dotnet workload install maui-android**. The project supports the standard Android SDK locations and the **AndroidSdkDirectory** and **JavaSdkDirectory** build properties for a custom SDK or JDK location.

## Connect a physical phone

Run the API on the primary Windows computer over HTTPS, using a certificate whose hostname or IP matches the server address and whose issuer the phone trusts. Configure the Kestrel HTTPS endpoint and its certificate, set **Inventory__AccessKey**, and optionally set a separate **Inventory__EditKey**. A phone with the editor key can submit changes. The API service's Windows account needs the SQL **InventoryViewer** role for lookup, or **InventoryEditor** if server editing is enabled.

Allow the API's HTTPS port on the private LAN and enter its address in the mobile app, for example **https://inventory.example.com:5443**. The phone connects to the API port. The API uses Windows authentication to connect to SQL Server. The emulator's plain HTTP option is restricted to loopback development and is unavailable in an Android release build.

## GitHub APKs and updates

Use **Parts-Shed-Android-arm64.apk** on a 64-bit ARM phone or **Parts-Shed-Android-x64.apk** in an x64 emulator. The current GitHub APKs are signed testing builds. They check the latest GitHub release when opened and from **Settings → Check GitHub for updates**. If you accept an update, the app opens the matching APK download and Android handles installation.

For future store distribution, build Android with **-p:PartsShedDistributionChannel=store** to omit the GitHub update check. Store distribution will use the store's update mechanism. GitHub APKs use the existing testing signing key so they can update earlier testing builds. Android requires matching signing identities for an in-place update.

## Future targets

The Android project can include the iOS target with **-p:IncludeIos=true** on a Mac with the compatible Xcode and .NET MAUI iOS workloads. Plan to verify local-network permissions, scanning, signing, and print/export on actual iPhones.

Standalone mode should use a separate editable SQLite inventory and its own stock ledger. Keep that database separate from the server cache so a sync cannot replace a standalone inventory.
