using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using FarmInventory.Shared;
using QRCoder;

sealed partial class Inventory
{
    sealed class MobileServerSession
    {
        public string Address;
        public string ViewerKey;
        public string EditorKey;
    }

    TabPage CreateMobilePairingPage()
    {
        var page = new TabPage("Mobile pairing");
        var panel = SettingsPanel(page);
        var address = new TextBox { Width = 420, MaxLength = 255, AccessibleName = "Mobile API address" };
        var key = new TextBox { Width = 420, MaxLength = 256, UseSystemPasswordChar = true, AccessibleName = "Access key" };
        var load = new Button { Text = "Load running server", AutoSize = true };
        var show = new Button { Text = "Show pairing QR", AutoSize = true };
        var role = new ComboBox { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Access level" };
        var message = new Label { AutoSize = true, MaximumSize = new Size(555, 0) };
        var picture = new PictureBox { Size = new Size(250, 250), SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Mobile pairing QR code" };
        MobileServerSession session = null;

        Action clear = () => {
            var oldImage = picture.Image;
            picture.Image = null;
            picture.Visible = false;
            if (oldImage != null) oldImage.Dispose();
        };
        Action loadServer = () => {
            clear();
            session = ReadMobileSession();
            role.Items.Clear();
            role.Enabled = session != null;
            if (session != null)
            {
                address.Text = session.Address;
                role.Items.Add("Viewer");
                if (session.EditorKey.Length > 0) role.Items.Add("Editor");
                role.SelectedIndex = 0;
                message.Text = "Choose an access level, then show the QR code.";
            }
            else
            {
                address.Clear();
                key.Clear();
                message.Text = "Start the inventory API or enter its address and an issued access key.";
            }
        };
        role.SelectedIndexChanged += delegate {
            if (session != null && role.SelectedIndex >= 0)
                key.Text = role.SelectedIndex == 0 ? session.ViewerKey : session.EditorKey;
        };
        address.TextChanged += delegate { clear(); };
        key.TextChanged += delegate { clear(); };
        load.Click += delegate { loadServer(); };
        show.Click += delegate {
            clear();
            try
            {
                var profile = new PairingProfile(address.Text.Trim(), key.Text.Trim());
                picture.Image = RenderPairingQr(profile);
                picture.Visible = true;
                message.Text = "On Android, open Settings and tap Scan pairing QR. Share the code only with the intended user.";
                panel.ScrollControlIntoView(picture);
            }
            catch (FormatException error) { message.Text = error.Message; }
        };
        page.VisibleChanged += delegate { if (!page.Visible) clear(); };
        page.Disposed += delegate { clear(); };
        var inputs = new TableLayoutPanel { Width = 555, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2, RowCount = 2 };
        inputs.Controls.Add(Caption("API address"), 0, 0);
        inputs.Controls.Add(address, 1, 0);
        inputs.Controls.Add(Caption("Access key"), 0, 1);
        inputs.Controls.Add(key, 1, 1);
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        actions.Controls.AddRange(new Control[] { load, role, show });
        panel.Controls.AddRange(new Control[] { inputs, actions, message, picture });
        loadServer();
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

    static MobileServerSession ReadMobileSession()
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
            if (values.Length != 5 || !int.TryParse(values[0], out pid) || !long.TryParse(values[1], out started))
                return null;
            using (var server = Process.GetProcessById(pid))
            {
                if (server.ProcessName != "FarmInventory.Api" ||
                    Math.Abs(server.StartTime.ToUniversalTime().Ticks - started) > TimeSpan.TicksPerSecond)
                    return null;
            }
            return new MobileServerSession { Address = values[2], ViewerKey = values[3], EditorKey = values[4] };
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (CryptographicException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
