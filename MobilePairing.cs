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
        var page = new TabPage("Bind phone");
        var panel = SettingsPanel(page);
        var status = new Label { AutoSize = true, MaximumSize = new Size(600, 0), Font = new Font("Segoe UI", 10, FontStyle.Bold) };
        var address = new TextBox { Width = 420, MaxLength = 255, AccessibleName = "Mobile API address" };
        var key = new TextBox { Width = 420, MaxLength = 256, UseSystemPasswordChar = true, AccessibleName = "Lookup access key" };
        var allowEdit = new CheckBox { Text = "Allow the phone to change parts and stock", AutoSize = true, AccessibleName = "Allow phone editing" };
        var editKey = new TextBox { Width = 420, MaxLength = 256, UseSystemPasswordChar = true, Enabled = false, AccessibleName = "Editing key" };
        var load = new Button { Text = "Load running server", AutoSize = true };
        var show = new Button { Text = "Show QR code", AutoSize = true };
        var copy = new Button { Text = "Copy code", AutoSize = true, Enabled = false };
        var message = new Label { AutoSize = true, MaximumSize = new Size(600, 0) };
        var picture = new PictureBox { Size = new Size(320, 320), SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Phone binding QR code" };
        string code = null;
        bool loading = false;

        Action clear = () => {
            code = null;
            copy.Enabled = false;
            var oldImage = picture.Image;
            picture.Image = null;
            picture.Visible = false;
            if (oldImage != null) oldImage.Dispose();
        };
        Action render = () => {
            clear();
            try
            {
                string editing = allowEdit.Checked ? editKey.Text.Trim() : "";
                if (allowEdit.Checked && editing.Length == 0)
                    throw new FormatException("Enter the editing key from the inventory API, or clear the editing option.");
                var profile = new PairingProfile(address.Text.Trim(), key.Text.Trim(), editing.Length == 0 ? null : editing);
                code = profile.ToCode();
                picture.Image = RenderPairingQr(profile);
                picture.Visible = true;
                copy.Enabled = true;
                message.Text = "Scan this QR code in the Parts Shed phone app under Settings → Mobile pairing. The phone saves the connection and syncs by itself. Share the code only with the intended user.";
                panel.ScrollControlIntoView(picture);
            }
            catch (FormatException error) { message.Text = error.Message; }
        };
        Action loadServer = () => {
            MobileServerSession session = null;
            loading = true;
            try
            {
                clear();
                session = ReadMobileSession();
                bool hasEditor = session != null && session.EditorKey.Length > 0;
                allowEdit.Checked = hasEditor;
                editKey.Enabled = hasEditor;
                if (session != null)
                {
                    address.Text = session.Address;
                    key.Text = session.ViewerKey;
                    editKey.Text = session.EditorKey;
                    status.Text = "Running server found on this computer.";
                    status.ForeColor = Color.FromArgb(20, 82, 62);
                }
                else
                {
                    address.Clear();
                    key.Clear();
                    editKey.Clear();
                    status.Text = "No running server found.";
                    status.ForeColor = Color.FromArgb(138, 83, 0);
                }
            }
            finally { loading = false; }
            if (session != null)
            {
                render();
            }
            else
            {
                message.Text = "Start the inventory API on this computer and click Load running server. Or enter the address and keys below. For automatic loading, start the API with Inventory__PairingAddress set to its reachable HTTPS address.";
            }
        };
        address.TextChanged += delegate { if (!loading) clear(); };
        key.TextChanged += delegate { if (!loading) clear(); };
        editKey.TextChanged += delegate { if (!loading) clear(); };
        allowEdit.CheckedChanged += delegate {
            if (loading) return;
            editKey.Enabled = allowEdit.Checked;
            if (picture.Visible) render();
        };
        load.Click += delegate { loadServer(); };
        show.Click += delegate { render(); };
        copy.Click += delegate {
            if (code == null) return;
            try
            {
                Clipboard.SetText(code);
                message.Text = "Pairing code copied. Use Paste pairing code in the phone app Settings if QR scanning is not possible.";
            }
            catch (Exception error) { message.Text = "Could not copy the code: " + error.Message; }
        };
        page.VisibleChanged += delegate { if (!page.Visible) clear(); };
        page.Disposed += delegate { clear(); };
        var inputs = new TableLayoutPanel { Width = 600, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2, RowCount = 3 };
        inputs.Controls.Add(Caption("API address"), 0, 0);
        inputs.Controls.Add(address, 1, 0);
        inputs.Controls.Add(Caption("Access key"), 0, 1);
        inputs.Controls.Add(key, 1, 1);
        inputs.Controls.Add(Caption("Editing key"), 0, 2);
        inputs.Controls.Add(editKey, 1, 2);
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        actions.Controls.AddRange(new Control[] { load, allowEdit, show, copy });
        panel.Controls.AddRange(new Control[] { status, inputs, actions, message, picture });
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
