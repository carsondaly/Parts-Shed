# Windows setup and daily use

Parts Shed uses a Windows WinForms app backed by SQL Server Express with Windows authentication.

## Install

1. Download **Parts-Shed-Windows-Setup.exe** from the latest GitHub release and run it. On the installation type page, choose **Server - This computer stores the shared inventory** or **No server - Connect to a server computer**, then enter the SQL Server instance or address. The installer copies the files, initializes the database for Server mode, and adds a Parts Shed Start menu shortcut. To build from source on Windows, install the .NET 10 SDK and Inno Setup 6, then run **powershell.exe -NoProfile -ExecutionPolicy Bypass -File Build.ps1** and **powershell.exe -NoProfile -ExecutionPolicy Bypass -File Build-Installer.ps1 -SkipBuild** from the repository root. The build writes the app files, the update zip **Parts-Shed-Windows-Setup.zip**, and the installer exe **Parts-Shed-Windows-Setup.exe** to **dist**.
2. On the main computer, choose **Server** and keep the default **lpc:.\SQLEXPRESS**. Setup reuses the local instance if it exists. If it is missing, review and accept the Microsoft license terms in the wizard. Setup downloads SQL Server 2022 Express from Microsoft, asks for Windows administrator approval, and installs its Database Engine before creating the Parts Shed database.
3. To use another SQL Server instance, enter its address. The Windows account running setup must be able to create or update the Parts Shed database on that instance. Use the Windows installer EXE to provision a missing SQL Server instance. The legacy ZIP requires an existing instance.
4. For a second computer, enable TCP/IP on the server's SQL Server instance, assign a fixed TCP port, restart the SQL Server service, and allow that port in Windows Firewall for the private LAN. Use a Windows account that the SQL Server can authenticate.
5. Grant the second computer's account the **InventoryViewer** database role. Copy **Parts-Shed-Windows-Setup.exe** or the **dist** folder to the second computer, run setup, and choose **No server**. Then open Parts Shed. In **Settings → Server connection**, click **Find servers on this network**, select the primary computer, and click **Connect to selected server**. You can also type the address and port by hand, such as **tcp:FARM-OFFICE,51433**. The server computer must be awake and reachable.

Use SQL Server Management Studio or another SQL client as an administrator to run the following for the Viewer. Replace the example with the Windows identity recognized by the server. Reuse an existing login or database user if already provisioned.

    USE master;
    CREATE LOGIN [FARM-OFFICE\InventoryReader] FROM WINDOWS;
    USE FarmInventory;
    CREATE USER [FARM-OFFICE\InventoryReader] FOR LOGIN [FARM-OFFICE\InventoryReader];
    ALTER ROLE InventoryViewer ADD MEMBER [FARM-OFFICE\InventoryReader];

For operators who need to edit inventory on the primary computer, create their login and database user, then add them to **InventoryEditor**.

## Silent install

For scripted installs, the same installer accepts silent parameters:

    Parts-Shed-Windows-Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /MODE=Server /SERVER=lpc:.\SQLEXPRESS
    Parts-Shed-Windows-Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /MODE=NoServer /SERVER=tcp:FARM-OFFICE,51433

Use `/MODE=Server` for the server computer and `/MODE=NoServer` for a Viewer computer. `NoServer`, `Viewer`, and `No server` are accepted for no server mode. Without `/MODE`, the installer uses Server mode. Optional parameters: `/DIR="C:\path"` changes the install folder, and `/SKIPSHORTCUT=1` does not create the Start menu shortcut. The installer returns exit code 0 when the files are installed. A failed database step shows a message; check the install folder's `installation.txt`.

For a silent Server install that needs SQL Server Express, review [Microsoft’s SQL Server 2022 Express license terms](https://www.microsoft.com/content/dam/microsoft/usetm/documents/sql-server/sql-server-2022-developer-express-evaluation/retail-packaged/SQLServer2022_SQLServer2022DeveloperExpressEvaluation_English.pdf), then pass `/ACCEPTSQLSERVERLICENSETERMS=1` after accepting them. Run setup from an elevated prompt for unattended provisioning.

On Windows with the .NET 10 SDK, Inno Setup 6, and SQL Server Express, run **powershell.exe -NoProfile -ExecutionPolicy Bypass -File Test-WindowsBuild.ps1** to build everything and test both modes with silent installs in a temporary folder. Pass **-KeepInstall** to keep the test folder, or **-NoServerAddress tcp:HOST,PORT** if the local SQL Server TCP address cannot be read from the registry.

## Daily use

- Add machines from **Equipment**. The name or unit ID is optional. Unnamed machines display their make and model. Any name you enter must be unique.
- Add a part with its part number, description, bin, reorder level, and optional part page URL. Check every machine it fits. Filter the parts list by machine or search by part number, description, or bin.
- Open **Receive stock** or **Use stock**. Search and double-click a part to queue it, or focus **Scan barcode** and scan with a keyboard-style scanner configured to send Enter. Entering a code manually and pressing Enter works too. A scan matches the saved barcode first, then the part number. Each scan adds one unit. Select a queued row to adjust its quantity or assign stock use to compatible equipment, then click **Update line**.
- In **Receive stock**, use **Add new part** to register an item in the parts catalog and queue it. An unknown scan offers to fill the barcode for you. The catalog entry is saved when you add it. Stock changes only after you confirm the batch. **Stock history** lists receipts and usage.
- Open **Customize toolbar** to choose and reorder commands or save frequently used website links. Toolbar preferences are stored per Windows user.
- Open **Reports** on the toolbar and choose **Consumables** or **Stock history**. The selected report loads automatically. Click **Print** to choose a printer.
- The **Consumables** report lists parts marked as consumable, sorted by the make of linked equipment. A part appears once per linked make and has one shared stock count. Parts without a linked make appear under **Unspecified**. The report includes reorder status and saved part links.

## Update an existing installation

Run the new installer (or **Setup.cmd** from the update zip) in **Server** mode first. Setup adds any missing inventory fields and tables to the existing database. Then run the new setup in **No server** mode on any second computer.

Parts Shed checks the latest GitHub release when it opens. You can also use **Settings → Updates → Check GitHub for updates**. If you accept an update, the app verifies the downloaded installer against GitHub's SHA-256 checksum before opening setup with your current installation role and server address filled in. The same tab accepts an extracted setup bundle for a manual update. Apply shared database updates on the Primary before updating Viewers.

## Manage the server connection

Open **Settings → Server connection** to test and save a SQL Server instance name or an address such as **tcp:192.168.1.50,51433**. The SQL Server TCP port and firewall must already be configured on the Primary for remote connections. The page lists this computer’s active IPv4 addresses. **Open Windows IP settings** opens Windows Settings, where you can select the connected Ethernet or Wi-Fi network and edit **IP assignment**.

### Find the primary computer on the network

A Primary installation shares its SQL Server address on the local network when **Let other Parts Shed computers find this server on the local network** is checked. It reads the TCP port from the local SQL Server settings, so enable TCP/IP on that instance with a fixed port first. The page shows the shared addresses, or says why it cannot share. Discovery uses UDP port 45893. Allow Parts Shed for private networks in Windows Firewall when Windows asks, or add the rule by hand.

A Viewer installation uses **Find servers on this network**. The Viewer sends one broadcast request and lists every Primary computer that answers with its name and SQL address. **Connect to selected server** tries each shared address, saves the first one that connects, and refreshes the inventory. Discovery only gives the Viewer the address. The Viewer still needs a SQL Server login and the **InventoryViewer** role on the primary computer.

## Bind a phone

Use the Windows **Setup.exe** on the Primary computer. Setup installs the mobile server and configures Windows Firewall for the local Private or Domain network. Windows may ask for administrator permission while setup adds the firewall rule. The mobile server starts when the installing Windows user signs in, and opening the Primary desktop app starts it if needed.

On Windows, open **Settings → Bind phone**. The pairing QR code appears automatically when this computer has an active Ethernet or Wi-Fi connection. Select **Allow this phone to change inventory** before scanning if the phone should have editing access. Connect the phone to the same local network, open **Settings → Mobile pairing**, and scan. The phone syncs immediately and keeps a read-only copy for offline use. Share the QR code only with the intended user.

The legacy Windows update ZIP can still update the desktop app. Use **Setup.exe** to install the mobile server.
