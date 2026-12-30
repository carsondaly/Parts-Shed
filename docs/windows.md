# Windows setup and daily use

Parts Shed uses a Windows WinForms app backed by SQL Server Express with Windows authentication.

## Install

1. Download and extract **Parts-Shed-Windows-Setup.zip** from the latest GitHub release. To build the bundle from source, install the .NET 10 SDK and run **powershell.exe -NoProfile -ExecutionPolicy Bypass -File Build.ps1** from the repository root. The build writes the setup bundle to **dist**.
2. On the main computer, install SQL Server Express with Database Engine Services and add the Windows account running setup as a SQL Server administrator during SQL Server installation.
3. Open **Setup.cmd** in the extracted bundle or **dist** folder and choose **Primary**. The default **lpc:.\SQLEXPRESS** connects directly to the local instance. Setup initializes the FarmInventory database and adds a Parts Shed Start menu shortcut.
4. For a second computer, enable TCP/IP on the primary SQL Server instance, assign a fixed TCP port, restart the SQL Server service, and allow that port in Windows Firewall for the private LAN. Use a Windows account that the primary SQL Server can authenticate.
5. Grant the second computer's account the **InventoryViewer** database role. Copy the full **dist** folder to the second computer, choose **Viewer** in Setup, and enter the primary computer's address and port, such as **tcp:FARM-OFFICE,51433**. The primary computer must be awake and reachable.

Use SQL Server Management Studio or another SQL client as an administrator to run the following for the Viewer. Replace the example with the Windows identity recognized by the server. Reuse an existing login or database user if already provisioned.

    USE master;
    CREATE LOGIN [FARM-OFFICE\InventoryReader] FROM WINDOWS;
    USE FarmInventory;
    CREATE USER [FARM-OFFICE\InventoryReader] FOR LOGIN [FARM-OFFICE\InventoryReader];
    ALTER ROLE InventoryViewer ADD MEMBER [FARM-OFFICE\InventoryReader];

For operators who need to edit inventory on the primary computer, create their login and database user, then add them to **InventoryEditor**.

## Daily use

- Add machines from **Equipment**. The name or unit ID is optional. Unnamed machines display their make and model. Any name you enter must be unique.
- Add a part with its part number, description, bin, reorder level, and optional part page URL. Check every machine it fits. Filter the parts list by machine or search by part number, description, or bin.
- Open **Receive stock** or **Use stock**. Search and double-click a part to queue it, or focus **Scan barcode** and scan with a keyboard-style scanner configured to send Enter. Entering a code manually and pressing Enter works too. A scan matches the saved barcode first, then the part number. Each scan adds one unit. Select a queued row to adjust its quantity or assign stock use to compatible equipment, then click **Update line**.
- In **Receive stock**, use **Add new part** to register an item in the parts catalog and queue it. An unknown scan offers to fill the barcode for you. The catalog entry is saved when you add it. Stock changes only after you confirm the batch. **Stock history** lists receipts and usage.
- Open **Customize toolbar** to choose and reorder commands or save frequently used website links. Toolbar preferences are stored per Windows user.
- Open **Reports** on the toolbar and choose **Consumables** or **Stock history**. The selected report loads automatically. Click **Print** to choose a printer.
- The **Consumables** report lists parts marked as consumable, sorted by the make of linked equipment. A part appears once per linked make and has one shared stock count. Parts without a linked make appear under **Unspecified**. The report includes reorder status and saved part links.

## Update an existing installation

Run the new **Setup.cmd** in **Primary** mode first. Setup adds any missing inventory fields and tables to the existing database. Then run the new setup bundle in **Viewer** mode on any second computer.

Parts Shed checks the latest GitHub release when it opens. You can also use **Settings → Updates → Check GitHub for updates**. If you accept an update, the app verifies the downloaded installer against GitHub's SHA-256 checksum before opening setup with your current installation role and server address filled in. The same tab accepts an extracted setup bundle for a manual update. Apply shared database updates on the Primary before updating Viewers.

## Manage the server connection

Open **Settings → Server connection** to test and save a SQL Server instance name or an address such as **tcp:192.168.1.50,51433**. The SQL Server TCP port and firewall must already be configured on the Primary for remote connections. The page lists this computer’s active IPv4 addresses. **Open Windows IP settings** opens Windows Settings, where you can select the connected Ethernet or Wi-Fi network and edit **IP assignment**.

The Android app connects through a separate inventory API. See [the Android build and server guide](https://github.com/carsondaly/Parts-Shed/blob/main/Mobile/README.md).
