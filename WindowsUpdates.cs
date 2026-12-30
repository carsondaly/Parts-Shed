using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using FarmInventory.Shared;

sealed partial class Inventory
{
    bool checkingUpdates;
    const int MaximumWindowsBundleBytes = 32 * 1024 * 1024;
    static readonly string[] WindowsBundleFiles = { "FarmInventory.exe", "QRCoder.dll", "Database.sql", "Setup.ps1", "Setup.cmd", "README.md" };

    async Task<bool> CheckForWindowsUpdate(Form owner, bool manual)
    {
        if (checkingUpdates) return false;
        checkingUpdates = true;
        bool accepted = false;
        try
        {
            var installed = Assembly.GetExecutingAssembly().GetName().Version;
            var update = await ReleaseUpdates.FindAsync(installed, ReleaseUpdates.WindowsAsset);
            if (owner.IsDisposed || !owner.Visible) return false;
            if (update == ReleaseAsset.None)
            {
                if (manual) MessageBox.Show(owner, "No newer Windows release is available.", "Parts Shed");
                return false;
            }
            string message = "Parts Shed " + update.Version.ToString(3) + " is available. Download it and open setup? The app will close when setup opens.";
            accepted = MessageBox.Show(owner, message, "Parts Shed update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes;
            if (!accepted) return false;
            owner.UseWaitCursor = true;
            string folder = await DownloadWindowsUpdate(update);
            if (owner.IsDisposed || !owner.Visible) return false;
            if (ReadUpdateVersion(folder).ToString(3) != update.Version.ToString(3))
                throw new InvalidDataException("The downloaded installer version does not match the release.");
            OpenUpdateSetup(folder);
            return true;
        }
        catch (Exception error)
        {
            if ((manual || accepted) && !owner.IsDisposed && owner.Visible)
                MessageBox.Show(owner, error.Message, "Parts Shed update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        finally
        {
            if (!owner.IsDisposed) owner.UseWaitCursor = false;
            checkingUpdates = false;
        }
    }

    static async Task<string> DownloadWindowsUpdate(ReleaseAsset update)
    {
        if (update.Size > MaximumWindowsBundleBytes || update.Digest == null ||
            !System.Text.RegularExpressions.Regex.IsMatch(update.Digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("GitHub did not provide a valid installer checksum or size.");
        byte[] bytes;
        using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = MaximumWindowsBundleBytes })
            bytes = await client.GetByteArrayAsync(update.Address).ConfigureAwait(false);
        return VerifyAndExtractWindowsUpdate(update, bytes);
    }

    static string VerifyAndExtractWindowsUpdate(ReleaseAsset update, byte[] bytes)
    {
        using (var sha = SHA256.Create())
        {
            string checksum = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            if (bytes.LongLength != update.Size || !string.Equals(checksum, update.Digest.Substring(7), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The installer download failed checksum verification.");
        }

        using (var stream = new MemoryStream(bytes))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            if (archive.Entries.Count != WindowsBundleFiles.Length ||
                !WindowsBundleFiles.All(name => archive.Entries.Count(entry => entry.FullName == name) == 1) ||
                archive.Entries.Sum(entry => entry.Length) > MaximumWindowsBundleBytes)
                throw new InvalidDataException("The downloaded package is not a complete Parts Shed installer.");
            string folder = Path.Combine(Path.GetTempPath(), "PartsShed-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            foreach (string name in WindowsBundleFiles)
                archive.GetEntry(name).ExtractToFile(Path.Combine(folder, name));
            return folder;
        }
    }
}
