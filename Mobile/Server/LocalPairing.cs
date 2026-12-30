using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using FarmInventory.Shared;

[SupportedOSPlatform("windows")]
static class LocalPairing
{
    public static void Publish(PairingProfile viewer, string? editorKey)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FarmPartsInventory");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "mobile-pairing.dat");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var process = Process.GetCurrentProcess();
        var details = string.Join("\n", process.Id.ToString(CultureInfo.InvariantCulture),
            process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
            viewer.Address, viewer.AccessKey, editorKey ?? "", viewer.CertificateSha256 ?? "");
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(Encoding.UTF8.GetBytes(details), null, DataProtectionScope.CurrentUser));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
