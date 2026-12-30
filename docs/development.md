# Development

| Path | Purpose |
| --- | --- |
| `Inventory.cs`, `MobilePairing.cs` | Windows desktop UI, inventory workflows, and mobile pairing QR codes |
| `Database.sql` | SQL Server schema and upgrades run by Primary setup |
| `Build.ps1`, `Setup.ps1`, `Setup.cmd` | Desktop build and Primary or Viewer installation |
| `Mobile/App` | .NET MAUI Android app |
| `Mobile/Server` | ASP.NET Core API that connects the mobile app to the Primary database |
| `Mobile/Shared` | Shared inventory and pairing data formats |

SQL Server is the shared inventory. Android syncs a read-only SQLite snapshot for offline lookup. Connected changes go through the API, where stock batches are checked and applied in a single database transaction.

## Where to test changes

- Build and install the Windows app using the [Windows guide](windows.md).
- Build the Android app and start the development API using the [Android guide](../Mobile/README.md).
- For catalog or stock changes, check that Windows and Android see the same balance after a sync. For Android changes, also check lookup in airplane mode. Camera scanning and printing need an Android device or a suitable emulator to verify.

iPhone has project scaffolding and still needs build and device validation. A standalone mobile inventory with backup and restore is planned.

## Release conventions

Keep the Windows assembly version and Android display version aligned with the GitHub tag **vMAJOR.MINOR.PATCH**, and increment Android's application version code. Upload the setup zip as **Parts-Shed-Windows-Setup.zip** and the signed APKs as **Parts-Shed-Android-arm64.apk** and **Parts-Shed-Android-x64.apk**. The apps check the latest published, stable release. Include all three assets before making a release available to the updater.
