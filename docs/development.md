# Development

| Path | Purpose |
| --- | --- |
| `Inventory.cs`, `MobilePairing.cs` | Windows desktop UI, inventory workflows, and the single-QR phone binding in Settings |
| `ServerDiscovery.cs` | Local-network discovery so a Viewer computer can find the Primary SQL Server |
| `assets`, `Mobile/App/Resources` | Parts Shed logo, shed mark, desktop icon, app icon, and splash screen |
| `Database.sql` | SQL Server schema and upgrades run by Primary setup |
| `Build.ps1`, `Build-Installer.ps1`, `Test-WindowsBuild.ps1`, `Setup.ps1`, `Setup.cmd`, `installer` | Desktop build, exe installer build (Inno Setup), Windows installer tests, and Server or No server installation |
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

Keep the Windows assembly version and Android display version aligned with the GitHub tag **vMAJOR.MINOR.PATCH**, and increment Android's application version code. Upload the Windows installer as **Parts-Shed-Windows-Setup.exe**, the update bundle as **Parts-Shed-Windows-Setup.zip**, and the signed APKs as **Parts-Shed-Android-arm64.apk** and **Parts-Shed-Android-x64.apk**. The apps check the latest published, stable release. Include all four assets before making a release available to the updater.

To publish with GitHub Actions, push the version tag and manually run **.github/workflows/release.yml** on that tag. The workflow builds the Windows app, the exe installer (Inno Setup), the update zip, and both signed APKs on Windows runners, then publishes a GitHub release with all four assets. Add these repository secrets for Android signing before the first tagged build:

- `ANDROID_KEYSTORE_BASE64`: the base64 text of the existing testing keystore file. Do not store the keystore in the repository.
- `ANDROID_KEYSTORE_PASSWORD`: the keystore password.
- `ANDROID_KEY_ALIAS`: the key alias.
- `ANDROID_KEY_PASSWORD`: the key password.

Reuse the existing testing keystore so phones with the current testing build can install the new APK in place.

For a manual Windows build, run **Build.ps1**, then **Build-Installer.ps1 -SkipBuild**. Both write to **dist**.
