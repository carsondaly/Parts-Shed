using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using FarmInventory.Shared;
using QRCoder;

sealed partial class Inventory
{
    static string MobileServerExecutable
    {
        get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FarmInventory.Api.exe"); }
    }

    void StartMobileServer()
    {
        if (ReadMobileSession() != null || !File.Exists(MobileServerExecutable)) return;
        using (Process.Start(new ProcessStartInfo(MobileServerExecutable, "--managed") {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
        })) { }
    }

    static string MobileAddress(PairingProfile profile)
    {
        var uri = new Uri(profile.Address);
        if (profile.CertificateSha256 == null || !uri.IsLoopback) return profile.Address;
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                (adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                 adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
            .Select(adapter => adapter.GetIPProperties())
            .OrderByDescending(properties => properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
            .SelectMany(properties => properties.UnicastAddresses)
            .Select(info => info.Address)
            .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.IsLoopback(ip) && !ip.ToString().StartsWith("169.254.", StringComparison.Ordinal));
        return address == null ? null : new UriBuilder("https", address.ToString(), uri.Port).Uri.GetLeftPart(UriPartial.Authority);
    }

    TabPage CreateMobilePairingPage()
    {
        var page = new TabPage("Bind phone");
        var panel = SettingsPanel(page);
        var status = new Label { AutoSize = true, MaximumSize = new Size(600, 0) };
        var allowEdit = new CheckBox {
            Text = "Allow this phone to change inventory", AutoSize = true, Enabled = false
        };
        var picture = new PictureBox {
            Size = new Size(320, 320), SizeMode = PictureBoxSizeMode.Zoom,
            AccessibleName = "Mobile pairing QR code", Visible = false
        };
        PairingProfile profile = null;
        bool loading = false;
        Action render = () => {
            var previous = picture.Image;
            picture.Image = null;
            picture.Visible = false;
            if (previous != null) previous.Dispose();
            if (profile == null) return;
            string address = MobileAddress(profile);
            if (address == null)
            {
                status.Text = "Connect this computer to Wi-Fi or Ethernet to show the pairing code.";
                return;
            }
            string key = allowEdit.Checked ? profile.EditKey : profile.AccessKey;
            picture.Image = RenderPairingQr(new PairingProfile(address, key, null, profile.CertificateSha256));
            picture.Visible = true;
            status.Text = "On the same network, open Settings → Mobile pairing on your phone and scan this code.";
        };
        page.Enter += async delegate {
            if (loading) return;
            loading = true;
            try
            {
                profile = null;
                render();
                allowEdit.Enabled = false;
                if (!File.Exists(MobileServerExecutable) && ReadMobileSession() == null)
                {
                    status.Text = "Install Parts Shed using the Windows installer to add the mobile server.";
                    return;
                }
                status.Text = "Starting the Parts Shed mobile server…";
                StartMobileServer();
                for (int attempt = 0; attempt < 30 && !page.IsDisposed; attempt++)
                {
                    profile = ReadMobileSession();
                    if (profile != null) break;
                    await Task.Delay(500);
                }
                if (page.IsDisposed) return;
                if (profile == null)
                {
                    status.Text = "The mobile server did not start. Reopen this tab to retry.";
                    return;
                }
                allowEdit.Enabled = profile.EditKey != null;
                render();
            }
            catch (Exception error)
            {
                if (!page.IsDisposed) status.Text = "Could not open mobile pairing. " + error.Message;
            }
            finally { loading = false; }
        };
        allowEdit.CheckedChanged += delegate { render(); };
        page.Disposed += delegate { if (picture.Image != null) picture.Image.Dispose(); };
        panel.Controls.AddRange(new Control[] { status, allowEdit, picture });
        return page;
    }

    static Bitmap RenderPairingQr(PairingProfile profile)
    {
        using (var generator = new QRCodeGenerator())
        using (var code = generator.CreateQrCode(profile.ToCode(), QRCodeGenerator.ECCLevel.M))
        using (var renderer = new PngByteQRCode(code))
        using (var stream = new MemoryStream(renderer.GetGraphic(8)))
        using (var image = Image.FromStream(stream))
            return new Bitmap(image);
    }

    static PairingProfile ReadMobileSession()
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FarmPartsInventory", "mobile-pairing.dat");
            if (!File.Exists(path)) return null;
            var values = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null,
                DataProtectionScope.CurrentUser)).Split('\n');
            int pid;
            long started;
            if ((values.Length != 5 && values.Length != 6) || !int.TryParse(values[0], out pid) || !long.TryParse(values[1], out started))
                return null;
            using (var server = Process.GetProcessById(pid))
            {
                if (server.ProcessName != "FarmInventory.Api" ||
                    Math.Abs(server.StartTime.ToUniversalTime().Ticks - started) > TimeSpan.TicksPerSecond)
                    return null;
            }
            return new PairingProfile(values[2], values[3], values[4], values.Length == 6 && values[5].Length != 0 ? values[5] : null);
        }
        catch (FormatException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (CryptographicException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
