using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyVersion("1.7.0.0")]
[assembly: AssemblyFileVersion("1.7.0.0")]
[assembly: AssemblyTitle("Parts Shed")]
[assembly: AssemblyProduct("Parts Shed")]

sealed class Store
{
    readonly string connectionString;

    public Store(string server)
    {
        connectionString = new SqlConnectionStringBuilder {
            DataSource = server, InitialCatalog = "FarmInventory",
            IntegratedSecurity = true, ConnectTimeout = 5
        }.ConnectionString;
    }

    static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, string sql, object[] values)
    {
        var command = new SqlCommand(sql, connection, transaction);
        for (int i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue("@p" + i, values[i] ?? DBNull.Value);
        return command;
    }

    public DataTable Query(string sql, params object[] values)
    {
        using (var connection = new SqlConnection(connectionString))
        using (var command = Command(connection, null, sql, values))
        using (var adapter = new SqlDataAdapter(command))
        {
            var table = new DataTable();
            adapter.Fill(table);
            return table;
        }
    }

    public void Write(Action<Func<string, object[], object>> action)
    {
        using (var connection = new SqlConnection(connectionString))
        {
            connection.Open();
            using (var transaction = connection.BeginTransaction())
            {
                action((sql, values) => {
                    using (var command = Command(connection, transaction, sql, values))
                        return command.ExecuteScalar();
                });
                transaction.Commit();
            }
        }
    }

    public void TestConnection(bool viewer)
    {
        Query(@"SELECT TOP (0) Id, Barcode, IsConsumable FROM dbo.Part;
            SELECT TOP (0) Id FROM dbo.Equipment;
            SELECT TOP (0) PartId FROM dbo.Fitment;
            SELECT TOP (0) Id FROM dbo.Movement;");
        if (!viewer && (int)Query("SELECT COALESCE(HAS_PERMS_BY_NAME('dbo.Movement', 'OBJECT', 'INSERT'), 0)").Rows[0][0] != 1)
            throw new InvalidOperationException("The Windows account needs inventory editing permissions for a Primary installation.");
    }
}

sealed class Entry : Form
{
    readonly FlowLayoutPanel fields = new FlowLayoutPanel {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, Padding = new Padding(14)
    };
    public Entry(string title, int height, Func<bool> save)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(485, height);
        MinimizeBox = MaximizeBox = false;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 4, 8, 0) };
        var ok = new Button { Text = "Save" };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
        ok.Click += delegate {
            try { if (save()) DialogResult = DialogResult.OK; }
            catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        Controls.Add(fields);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public T Field<T>(string label, T control) where T : Control
    {
        fields.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 3, 2) });
        control.Width = 430;
        fields.Controls.Add(control);
        return control;
    }

    public TextBox Input(string label, string value, int limit)
    {
        return Field(label, new TextBox { Text = value, MaxLength = limit });
    }
}

sealed partial class Inventory : Form
{
    Store store;
    string server;
    readonly ToolStripStatusLabel connectionStatus = new ToolStripStatusLabel();
    readonly bool viewer;
    readonly string preferences;
    DiscoveryResponder discovery;
    bool shareServer;
    readonly ToolStrip toolbar = new ToolStrip {
        GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(12, 6, 12, 6),
        BackColor = Color.FromArgb(243, 239, 227), ForeColor = Color.FromArgb(18, 50, 42),
        ImageScalingSize = new Size(24, 24)
    };
    readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
    readonly DataGridView parts = Grid(), equipment = Grid(), history = Grid();
    readonly TextBox search = new TextBox { Width = 220 };
    readonly ComboBox filter = new ComboBox { Width = 225, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Dictionary<string, Action> commands;
    readonly string[] available;
    List<string> toolbarItems;
    List<string> links = new List<string>();
    bool refreshing;
    const string LinkPrefix = "Link | ";
    const string HiddenPrefix = "Hidden | ";
    const string ToolbarVersion = "Toolbar version 2";
    const string EquipmentLabel = @"CASE WHEN e.Name <> '' THEN e.Name ELSE
        LTRIM(RTRIM(CONCAT(e.Make, ' ', e.Model))) END";

    static readonly Dictionary<string, string> ToolbarIcons = new Dictionary<string, string> {
        { "Parts", "\uE7B8" }, { "Equipment", "\uE772" }, { "Stock history", "\uE81C" },
        { "Reports", "\uE9F9" }, { "Refresh", "\uE72C" }, { "Open part link", "\uE71B" },
        { "Add part", "\uE710" }, { "Edit part", "\uE70F" }, { "Add equipment", "\uECC8" },
        { "Edit equipment", "\uE713" }, { "Receive stock", "\uE896" }, { "Use stock", "\uE898" },
        { "Customize toolbar", "\uE8CB" }, { "Settings", "\uE713" }
    };

    sealed class ToolbarColors : ProfessionalColorTable
    {
        static readonly Color Surface = Color.FromArgb(243, 239, 227);
        static readonly Color Hover = Color.FromArgb(221, 235, 225);
        public override Color ToolStripGradientBegin { get { return Surface; } }
        public override Color ToolStripGradientMiddle { get { return Surface; } }
        public override Color ToolStripGradientEnd { get { return Surface; } }
        public override Color ToolStripBorder { get { return Color.FromArgb(220, 212, 194); } }
        public override Color ButtonSelectedGradientBegin { get { return Hover; } }
        public override Color ButtonSelectedGradientMiddle { get { return Hover; } }
        public override Color ButtonSelectedGradientEnd { get { return Hover; } }
        public override Color ButtonSelectedBorder { get { return Color.FromArgb(169, 198, 180); } }
    }

    sealed class Choice
    {
        public int Id;
        public string Name;
        public override string ToString() { return Name; }
    }

    sealed class StockLine
    {
        public int PartId { get; set; }
        public string PartNumber { get; set; }
        public string Description { get; set; }
        public int Quantity { get; set; }
        public Choice Destination;
        public string Equipment { get { return Destination == null ? "" : Destination.Name; } }
    }

    public Inventory(string server, bool viewer, string preferences)
    {
        store = new Store(server);
        this.server = server;
        this.viewer = viewer;
        this.preferences = preferences;
        if (!viewer)
        {
            shareServer = ServerDiscovery.IsShareEnabled();
            UpdateDiscovery();
            try { StartMobileServer(); }
            catch (System.ComponentModel.Win32Exception) { }
        }
        FormClosed += delegate { if (discovery != null) discovery.Dispose(); };
        Text = "Parts Shed";
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(251, 248, 239);
        try
        {
            var icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (icon != null) Icon = icon;
        }
        catch (Exception) { }
        MinimumSize = new Size(820, 470);
        Size = new Size(1200, 700);
        StartPosition = FormStartPosition.CenterScreen;
        toolbar.Renderer = new ToolStripProfessionalRenderer(new ToolbarColors()) { RoundedEdges = false };
        commands = new Dictionary<string, Action> {
            { "Parts", () => tabs.SelectedIndex = 0 },
            { "Equipment", () => tabs.SelectedIndex = 1 },
            { "Stock history", () => tabs.SelectedIndex = 2 },
            { "Reports", ShowReports },
            { "Refresh", RefreshData },
            { "Open part link", OpenSelectedLink }
        };
        if (!viewer)
        {
            commands.Add("Add part", () => EditPart(null));
            commands.Add("Edit part", () => EditPart(Selected(parts)));
            commands.Add("Add equipment", () => EditEquipment(null));
            commands.Add("Edit equipment", () => EditEquipment(Selected(equipment)));
            commands.Add("Receive stock", () => MoveStock(false));
            commands.Add("Use stock", () => MoveStock(true));
        }
        available = commands.Keys.ToArray();
        toolbarItems = (viewer ? new[] { "Parts", "Equipment", "Stock history", "Reports", "Refresh", "Open part link" }
            : new[] { "Add part", "Edit part", "Add equipment", "Receive stock", "Use stock", "Reports", "Refresh", "Open part link" }).ToList();
        if (File.Exists(preferences))
        {
            var lines = File.ReadAllLines(preferences);
            links = lines.Select(line => line.StartsWith(HiddenPrefix) ? line.Substring(HiddenPrefix.Length) : line)
                .Where(line => line.StartsWith(LinkPrefix) && ValidUrl(line.Substring(LinkPrefix.Length))).Distinct().ToList();
            toolbarItems = lines.Where(line => commands.ContainsKey(line) || links.Contains(line)).Distinct().ToList();
            if (!lines.Contains(ToolbarVersion) && !toolbarItems.Contains("Reports"))
                toolbarItems.Add("Reports");
        }
        var searchBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 47, Padding = new Padding(8, 6, 0, 0), BackColor = Color.White };
        searchBar.Controls.AddRange(new Control[] { Caption("Find parts"), search, Caption("Fits equipment"), filter });
        SetupTab("Parts", parts, searchBar);
        SetupTab("Equipment", equipment, viewer ? null : ActionBar("Add equipment", "Edit equipment"));
        SetupTab("Stock history", history, null);
        var status = new StatusStrip { BackColor = Color.FromArgb(251, 248, 239) };
        connectionStatus.Text = InstallationMode + "  ·  " + server;
        status.Items.Add(connectionStatus);
        Controls.Add(tabs);
        Controls.Add(toolbar);
        Controls.Add(status);
        BuildToolbar();
        search.TextChanged += delegate { if (!refreshing) ApplyFilter(); };
        filter.SelectedIndexChanged += delegate { if (!refreshing) ApplyFilter(); };
        parts.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args) {
            if (args.RowIndex >= 0) Run(() => { if (viewer) OpenSelectedLink(); else EditPart(Selected(parts)); });
        };
        equipment.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args) {
            if (args.RowIndex >= 0 && !viewer) Run(() => EditEquipment(Selected(equipment)));
        };
        Shown += async delegate {
            Run(RefreshData);
            if (await CheckForWindowsUpdate(this, false)) Close();
        };
    }

    static Label Caption(string text)
    {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(8, 7, 4, 0) };
    }

    static DataGridView Grid()
    {
        var ink = Color.FromArgb(18, 50, 42);
        var grid = new DataGridView {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, MultiSelect = false, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
            EnableHeadersVisualStyles = false, GridColor = Color.FromArgb(231, 224, 207),
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            RowTemplate = { Height = 30 },
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = 34
        };
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(231, 239, 231);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = ink;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(231, 239, 231);
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = ink;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.DefaultCellStyle.Font = new Font("Segoe UI", 10);
        grid.DefaultCellStyle.ForeColor = ink;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(221, 235, 225);
        grid.DefaultCellStyle.SelectionForeColor = ink;
        grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 247, 240);
        return grid;
    }

    void SetupTab(string title, Control grid, Control top)
    {
        var page = new TabPage(title) { BackColor = Color.White };
        page.Controls.Add(grid);
        if (top != null) page.Controls.Add(top);
        tabs.TabPages.Add(page);
    }

    Control ActionBar(params string[] names)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(8, 5, 0, 0), BackColor = Color.White };
        foreach (string name in names)
        {
            var button = new Button { Text = name, AutoSize = true };
            button.Click += delegate { Run(commands[name]); };
            bar.Controls.Add(button);
        }
        return bar;
    }

    void Run(Action action)
    {
        try { action(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void BuildToolbar()
    {
        while (toolbar.Items.Count > 0)
        {
            var item = toolbar.Items[0];
            if (item.Image != null) item.Image.Dispose();
            item.Dispose();
        }
        var mark = BrandMark();
        if (mark != null)
        {
            var brand = new ToolStripLabel { Text = "Parts Shed", Image = mark, DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.FromArgb(18, 50, 42),
                Margin = new Padding(2, 0, 12, 0), ToolTipText = "Parts Shed" };
            toolbar.Items.Add(brand);
        }
        foreach (string item in toolbarItems)
        {
            string url = item.StartsWith(LinkPrefix) ? item.Substring(LinkPrefix.Length) : null;
            var button = ToolbarButton(url == null ? item : new Uri(url).Host, url == null ? ToolbarIcons[item] : "\uE71B");
            if (item == "Reports") button.BackColor = Color.FromArgb(221, 235, 225);
            if (url != null) button.ToolTipText = url;
            button.Click += delegate {
                Run(() => { if (commands.ContainsKey(item)) commands[item](); else OpenUrl(item.Substring(LinkPrefix.Length)); });
            };
            toolbar.Items.Add(button);
        }
        var editor = ToolbarButton("Customize toolbar", ToolbarIcons["Customize toolbar"]);
        editor.Alignment = ToolStripItemAlignment.Right;
        editor.Click += delegate { Run(EditToolbar); };
        toolbar.Items.Add(editor);
        var settings = ToolbarButton("Settings", ToolbarIcons["Settings"]);
        settings.Alignment = ToolStripItemAlignment.Right;
        settings.Click += delegate { Run(ShowSettings); };
        toolbar.Items.Add(settings);
    }

    string InstallationMode { get { return viewer ? "Viewer" : "Primary"; } }

    static string SettingsPath
    {
        get { return Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "installation.txt"); }
    }

    void SaveConnection(string address)
    {
        var updated = new Store(address);
        updated.TestConnection(viewer);
        string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, new[] { InstallationMode, address });
            File.Replace(temporary, SettingsPath, null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        store = updated;
        server = address;
        connectionStatus.Text = InstallationMode + "  ·  " + server;
    }

    void ShowSettings()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        using (var dialog = new Form { Text = "Settings", Font = Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(655, 560), MinimizeBox = false, MaximizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog })
        {
            var pages = new TabControl { Dock = DockStyle.Fill };
            var connection = new TabPage("Server connection");
            var updates = new TabPage("Updates");
            pages.TabPages.Add(connection);
            if (!viewer) pages.TabPages.Add(CreateMobilePairingPage());
            pages.TabPages.Add(updates);
            dialog.Controls.Add(pages);
            var networkPanel = SettingsPanel(connection);
            var updatePanel = SettingsPanel(updates);
            var address = new TextBox { Width = 570, Text = server, MaxLength = 255, AccessibleName = "SQL Server address" };
            var result = new Label { AutoSize = true, MaximumSize = new Size(575, 0) };
            var ipAddresses = new TextBox { Width = 570, Height = 70, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical, AccessibleName = "Local IPv4 addresses", Text = LocalIPv4Addresses() };
            var test = new Button { Text = "Test connection", AutoSize = true };
            var save = new Button { Text = "Save connection", AutoSize = true };
            var networkSettings = new Button { Text = "Open Windows IP settings", AutoSize = true };
            var refreshAddresses = new Button { Text = "Refresh addresses", AutoSize = true };
            var share = new CheckBox { Text = "Let other Parts Shed computers find this server on the local network",
                AutoSize = true, Checked = shareServer, Visible = !viewer };
            var shareStatus = new Label { AutoSize = true, MaximumSize = new Size(575, 0), Visible = !viewer };
            var find = new Button { Text = "Find servers on this network", AutoSize = true, Visible = viewer };
            var discovered = new ListBox { Width = 570, Height = 76, Visible = false, AccessibleName = "Discovered servers" };
            var connectFound = new Button { Text = "Connect to selected server", AutoSize = true, Visible = false };
            Action<Action> check = action => {
                try { dialog.UseWaitCursor = true; action(); }
                catch (Exception error) { result.Text = error.Message; }
                finally { dialog.UseWaitCursor = false; }
            };
            test.Click += delegate { check(() => {
                new Store(Required(address, "a SQL Server address")).TestConnection(viewer);
                result.Text = "Connected to FarmInventory using your Windows account.";
            }); };
            save.Click += delegate { check(() => {
                SaveConnection(Required(address, "a SQL Server address"));
                result.Text = "Server connection saved.";
                if (!viewer) shareStatus.Text = UpdateDiscovery();
                RefreshData();
            }); };
            share.CheckedChanged += delegate {
                if (viewer) return;
                shareServer = share.Checked;
                ServerDiscovery.SetShareEnabled(shareServer);
                shareStatus.Text = UpdateDiscovery();
            };
            find.Click += async delegate {
                find.Enabled = false;
                connectFound.Enabled = false;
                try
                {
                    result.Text = "Searching this network for a Parts Shed server…";
                    var servers = await Task.Run(() => ServerDiscovery.FindServers(TimeSpan.FromSeconds(2.5)));
                    discovered.Items.Clear();
                    foreach (var item in servers) discovered.Items.Add(item);
                    discovered.Visible = connectFound.Visible = servers.Count > 0;
                    if (servers.Count == 0)
                        result.Text = "No server found. Run Parts Shed in Primary mode on the other computer and keep both computers on the same network.";
                    else
                    {
                        discovered.SelectedIndex = 0;
                        result.Text = "Select the primary computer, then click Connect to selected server.";
                    }
                }
                catch (Exception error) { result.Text = error.Message; }
                finally { if (!dialog.IsDisposed) { find.Enabled = true; connectFound.Enabled = true; } }
            };
            connectFound.Click += delegate { check(() => {
                var selected = discovered.SelectedItem as DiscoveredServer;
                if (selected == null) throw new InvalidOperationException("Select a server from the list first.");
                Exception lastError = null;
                foreach (var candidate in selected.Addresses)
                {
                    try
                    {
                        SaveConnection(candidate);
                        address.Text = candidate;
                        result.Text = "Connected to " + selected.Name + " at " + candidate + ".";
                        RefreshData();
                        return;
                    }
                    catch (Exception error) { lastError = error; }
                }
                throw new InvalidOperationException("Could not connect to " + selected.Name +
                    ". Allow this Windows account in the primary computer's SQL Server. " +
                    (lastError == null ? "" : lastError.Message));
            }); };
            networkSettings.Click += delegate { check(() => {
                Process.Start(new ProcessStartInfo("ms-settings:network") { UseShellExecute = true });
            }); };
            refreshAddresses.Click += delegate { check(() => ipAddresses.Text = LocalIPv4Addresses()); };
            if (!viewer) shareStatus.Text = UpdateDiscovery();
            networkPanel.Controls.AddRange(new Control[] {
                Caption(InstallationMode + " installation · SQL Server address"),
                address, Caption("For a LAN connection, enter tcp:192.168.1.50,51433 using your server’s IP and port."),
                SettingsButtons(test, save), result,
                share, shareStatus,
                find, discovered, connectFound,
                Caption("This computer’s IPv4 addresses"), ipAddresses,
                SettingsButtons(networkSettings, refreshAddresses),
                Caption("In Windows, open the active adapter and edit IP assignment to set a static address.")
            });

            string bundle = null;
            var package = new Label { Text = "No update bundle selected.", AutoSize = true, MaximumSize = new Size(575, 0) };
            var choose = new Button { Text = "Choose update folder…", AutoSize = true };
            var checkOnline = new Button { Text = "Check GitHub for updates", AutoSize = true };
            var install = new Button { Text = "Open update setup", AutoSize = true, Enabled = false };
            checkOnline.Click += async delegate {
                checkOnline.Enabled = false;
                try
                {
                    if (await CheckForWindowsUpdate(dialog, true)) dialog.DialogResult = DialogResult.Retry;
                }
                finally { if (!checkOnline.IsDisposed) checkOnline.Enabled = true; }
            };
            choose.Click += delegate {
                using (var folder = new FolderBrowserDialog { Description = "Select the Parts Shed setup folder.", ShowNewFolderButton = false })
                {
                    if (folder.ShowDialog(dialog) != DialogResult.OK) return;
                    bundle = null;
                    install.Enabled = false;
                    try
                    {
                        var selected = ReadUpdateVersion(folder.SelectedPath);
                        package.Text = "Bundle version " + selected.ToString(3) + "  ·  " + folder.SelectedPath;
                        if (selected < version) package.Text += Environment.NewLine + "This bundle is older than the installed version.";
                        else { bundle = folder.SelectedPath; install.Enabled = true; }
                    }
                    catch (Exception error) { package.Text = error.Message; }
                }
            };
            install.Click += delegate {
                if (MessageBox.Show(dialog, "Parts Shed will close and open the selected setup bundle. Continue?",
                    "Install update", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                try
                {
                    OpenUpdateSetup(bundle);
                    dialog.DialogResult = DialogResult.Retry;
                }
                catch (Exception error) { package.Text = error.Message; }
            };
            updatePanel.Controls.AddRange(new Control[] {
                Caption("Installed version " + version.ToString(3)),
                SettingsButtons(checkOnline),
                Caption("Open a Parts Shed setup bundle to install an update or reinstall this version."),
                SettingsButtons(choose, install), package
            });
            if (dialog.ShowDialog(this) == DialogResult.Retry) Close();
        }
    }

    static FlowLayoutPanel SettingsPanel(TabPage page)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(14) };
        page.Controls.Add(panel);
        return panel;
    }

    static FlowLayoutPanel SettingsButtons(params Button[] buttons)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        row.Controls.AddRange(buttons);
        return row;
    }

    string UpdateDiscovery()
    {
        if (viewer) return "";
        if (discovery != null) { discovery.Dispose(); discovery = null; }
        if (!shareServer)
            return "Server sharing is off. Other Parts Shed computers cannot find this computer.";
        string[] addresses;
        try { addresses = ServerDiscovery.ShareAddresses(server); }
        catch (Exception error) { return "Could not read the network settings to share this server: " + error.Message; }
        if (addresses.Length == 0)
            return "This server has no reachable address to share. Enable TCP/IP on its SQL Server instance with a fixed port, allow that port in Windows Firewall, then click Save connection.";
        discovery = DiscoveryResponder.TryStart(Environment.MachineName, addresses);
        if (discovery == null)
            return "Parts Shed could not listen for other computers. Allow Parts Shed in Windows Firewall for private networks, then restart Parts Shed.";
        return "Other Parts Shed computers on this network can find this server at " + string.Join(", ", addresses) + ".";
    }

    static string LocalIPv4Addresses()
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses
                .Where(item => item.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(item.Address))
                .Select(item => adapter.Name + "  ·  " + item.Address));
        var lines = addresses.ToArray();
        return lines.Length == 0 ? "No active IPv4 address found." : string.Join(Environment.NewLine, lines);
    }

    static Version ReadUpdateVersion(string directory)
    {
        foreach (string item in WindowsBundleFiles)
            if (!File.Exists(Path.Combine(directory, item)))
                throw new InvalidOperationException("Select the complete Parts Shed setup folder.");
        var assembly = AssemblyName.GetAssemblyName(Path.Combine(directory, "FarmInventory.exe"));
        if (assembly.Name != "FarmInventory") throw new InvalidOperationException("This bundle does not contain Parts Shed.");
        return assembly.Version;
    }

    void OpenUpdateSetup(string directory)
    {
        var version = ReadUpdateVersion(directory);
        if (version < Assembly.GetExecutingAssembly().GetName().Version)
            throw new InvalidOperationException("Select a bundle at least as new as the installed version.");
        using (var process = Process.GetCurrentProcess())
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                "-NoProfile -STA -ExecutionPolicy Bypass -File \"" + Path.Combine(directory, "Setup.ps1") + "\" -WaitForProcessId " + process.Id) {
                UseShellExecute = false, CreateNoWindow = true
            };
            start.EnvironmentVariables["FARM_INVENTORY_UPDATE_MODE"] = InstallationMode;
            start.EnvironmentVariables["FARM_INVENTORY_UPDATE_SERVER"] = server;
            start.EnvironmentVariables["FARM_INVENTORY_UPDATE_DIRECTORY"] = Path.GetDirectoryName(SettingsPath);
            using (Process.Start(start)) { }
        }
    }

    static Image BrandMark()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PartsShed.shed.png"))
        {
            if (stream == null) return null;
            using (var image = Image.FromStream(stream)) return new Bitmap(image, new Size(26, 26));
        }
    }

    static ToolStripButton ToolbarButton(string text, string glyph)
    {
        var image = new Bitmap(24, 24);
        using (var graphics = Graphics.FromImage(image))
        using (var font = new Font("Segoe MDL2 Assets", 17, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(Color.FromArgb(20, 82, 62)))
        using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.DrawString(glyph, font, brush, new RectangleF(0, 0, 24, 24), format);
        }
        return new ToolStripButton(text, image) {
            DisplayStyle = ToolStripItemDisplayStyle.ImageAndText, TextImageRelation = TextImageRelation.ImageAboveText,
            Padding = new Padding(8, 4, 8, 4), Margin = new Padding(2, 1, 2, 1)
        };
    }

    void EditToolbar()
    {
        CheckedListBox items = null;
        using (var dialog = new Entry("Customize toolbar", 500, () => {
            var selected = items.CheckedItems.Cast<string>().ToList();
            var savedLinks = items.Items.Cast<string>().Where(item => item.StartsWith(LinkPrefix)).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(preferences));
            File.WriteAllLines(preferences, new[] { ToolbarVersion }.Concat(selected)
                .Concat(savedLinks.Except(selected).Select(link => HiddenPrefix + link)));
            toolbarItems = selected;
            links = savedLinks;
            BuildToolbar();
            return true;
        }))
        {
            items = dialog.Field("Check the tools and links to show", new CheckedListBox { Height = 240, CheckOnClick = true });
            foreach (string item in toolbarItems.Concat(available).Concat(links).Distinct())
                items.Items.Add(item, toolbarItems.Contains(item));
            var actions = dialog.Field("Change the order of the selected item", new FlowLayoutPanel { Height = 36 });
            foreach (int offset in new[] { -1, 1 })
            {
                var button = new Button { Text = offset < 0 ? "Move up" : "Move down", AutoSize = true };
                button.Click += delegate {
                    int index = items.SelectedIndex, destination = index + offset;
                    if (index < 0 || destination < 0 || destination >= items.Items.Count) return;
                    object item = items.Items[index];
                    bool enabled = items.GetItemChecked(index);
                    items.Items.RemoveAt(index);
                    items.Items.Insert(destination, item);
                    items.SetItemChecked(destination, enabled);
                    items.SelectedIndex = destination;
                };
                actions.Controls.Add(button);
            }
            var url = dialog.Input("Common website URL", "", 2048);
            var linkActions = dialog.Field("Website shortcuts", new FlowLayoutPanel { Height = 36 });
            var add = new Button { Text = "Add link", AutoSize = true };
            add.Click += delegate {
                string value = url.Text.Trim();
                if (!ValidUrl(value)) { MessageBox.Show(dialog, "Enter an HTTP or HTTPS URL."); return; }
                string item = LinkPrefix + value;
                if (!items.Items.Contains(item)) items.Items.Add(item, true);
                items.SelectedItem = item;
                url.Clear();
            };
            var remove = new Button { Text = "Remove link", AutoSize = true };
            remove.Click += delegate {
                string selected = items.SelectedItem as string;
                if (selected != null && selected.StartsWith(LinkPrefix)) items.Items.Remove(selected);
            };
            linkActions.Controls.AddRange(new Control[] { add, remove });
            dialog.ShowDialog(this);
        }
    }

    static DataRow Selected(DataGridView grid)
    {
        var row = grid.CurrentRow == null ? null : grid.CurrentRow.DataBoundItem as DataRowView;
        if (row == null) throw new InvalidOperationException("Select a row first.");
        return row.Row;
    }

    static void Bind(DataGridView grid, DataTable table)
    {
        grid.DataSource = table;
        if (grid.Columns.Contains("Id")) grid.Columns["Id"].Visible = false;
        if (grid.Columns.Contains("StoredName")) grid.Columns["StoredName"].Visible = false;
    }

    List<Choice> EquipmentChoices()
    {
        return store.Query(@"SELECT e.Id, CASE WHEN e.Name <> '' AND (e.Make <> '' OR e.Model <> '')
            THEN CONCAT(e.Name, ' (', LTRIM(RTRIM(CONCAT(e.Make, ' ', e.Model))), ')') ELSE " +
            EquipmentLabel + " END AS Label FROM dbo.Equipment e WHERE e.IsArchived=0 ORDER BY Label, e.Id").Rows.Cast<DataRow>()
            .Select(row => new Choice { Id = (int)row["Id"], Name = (string)row["Label"] }).ToList();
    }

    void RefreshData()
    {
        var previous = filter.SelectedItem as Choice;
        refreshing = true;
        try
        {
            var choices = EquipmentChoices();
            choices.Insert(0, new Choice { Name = "All equipment" });
            filter.DataSource = choices;
            filter.SelectedItem = choices.Find(item => item.Id == (previous == null ? 0 : previous.Id)) ?? choices[0];
        }
        finally { refreshing = false; }
        LoadParts();
        Bind(equipment, store.Query("SELECT e.Id, e.Name AS StoredName, " + EquipmentLabel +
            " AS Equipment, e.Make, e.Model FROM dbo.Equipment e WHERE e.IsArchived=0 ORDER BY Equipment, e.Id"));
        Bind(history, LoadStockHistory());
    }

    DataTable LoadStockHistory()
    {
        return store.Query(@"SELECT m.RecordedUtc AS [Recorded (UTC)], p.Number AS [Part number],
            p.Description, m.Quantity AS [Stock change], CASE WHEN e.Id IS NOT NULL THEN " + EquipmentLabel + @" END AS Equipment
            FROM dbo.Movement m JOIN dbo.Part p ON p.Id = m.PartId
            LEFT JOIN dbo.Equipment e ON e.Id = m.EquipmentId ORDER BY m.Id DESC");
    }

    void ApplyFilter()
    {
        var view = parts.DataSource as DataTable;
        if (view == null) return;
        var selected = filter.SelectedItem as Choice;
        string term = search.Text.Trim();
        var ids = selected == null || selected.Id == 0 ? null : fitments[selected.Id];
        var matches = view.Rows.Cast<DataRow>().Where(row =>
            (ids == null || ids.Contains((int)row["Id"])) &&
            new[] { "Part number", "Description", "Bin", "Barcode" }.Any(column => Convert.ToString(row[column]).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0));
        ((DataTable)parts.DataSource).DefaultView.RowFilter = "Id IN (" +
            string.Join(",", matches.Select(row => ((int)row["Id"]).ToString()).DefaultIfEmpty("0")) + ")";
    }

    ILookup<int, int> fitments;

    void LoadParts()
    {
        fitments = store.Query("SELECT EquipmentId, PartId FROM dbo.Fitment").Rows.Cast<DataRow>()
            .ToLookup(row => (int)row["EquipmentId"], row => (int)row["PartId"]);
        Bind(parts, store.Query(@"SELECT p.Id, p.Number AS [Part number], p.Description, p.IsConsumable AS Consumable, p.Bin, p.Barcode,
            COALESCE(s.Quantity, 0) AS [On hand], p.ReorderLevel AS [Reorder level],
            CASE WHEN COALESCE(s.Quantity, 0) <= p.ReorderLevel THEN 'Reorder' ELSE '' END AS Status,
            COALESCE(f.Machines, '') AS [Fits equipment], p.SupplierUrl AS [Part link] FROM dbo.Part p
            OUTER APPLY (SELECT SUM(CONVERT(bigint, Quantity)) AS Quantity FROM dbo.Movement WHERE PartId = p.Id) s
            OUTER APPLY (SELECT STRING_AGG(CONVERT(nvarchar(max), " + EquipmentLabel + @"), ', ') WITHIN GROUP (ORDER BY e.Name, e.Id) AS Machines
                         FROM dbo.Fitment x JOIN dbo.Equipment e ON e.Id = x.EquipmentId WHERE x.PartId = p.Id AND e.IsArchived=0) f
            WHERE p.IsArchived=0 ORDER BY p.Number"));
        ApplyFilter();
    }

    DataTable LoadConsumables()
    {
        return store.Query(@"SELECT COALESCE(f.Make, '(Unspecified)') AS [Equipment manufacturer],
            p.Number AS [Part number], p.Description, p.Bin,
            COALESCE(s.Quantity, 0) AS [On hand], p.ReorderLevel AS [Reorder level],
            CASE WHEN COALESCE(s.Quantity, 0) <= p.ReorderLevel THEN 'Reorder' ELSE '' END AS Status,
            p.SupplierUrl AS [Part link]
            FROM dbo.Part p
            OUTER APPLY (SELECT DISTINCT e.Make FROM dbo.Fitment x
                         JOIN dbo.Equipment e ON e.Id = x.EquipmentId
                         WHERE x.PartId = p.Id AND e.IsArchived=0 AND e.Make <> '') f
            OUTER APPLY (SELECT SUM(CONVERT(bigint, Quantity)) AS Quantity FROM dbo.Movement WHERE PartId = p.Id) s
            WHERE p.IsConsumable = 1 AND p.IsArchived=0
            ORDER BY CASE WHEN f.Make IS NULL THEN 1 ELSE 0 END, f.Make, p.Number");
    }

    void ShowReports()
    {
        using (var report = new Form { Text = "Inventory Reports", StartPosition = FormStartPosition.CenterParent,
            Size = new Size(1080, 560), MinimumSize = new Size(720, 320), Font = Font })
        {
            var grid = Grid();
            grid.AccessibleName = "Report results";
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 45, Padding = new Padding(8, 5, 0, 0) };
            var types = new ComboBox { Width = 195, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Report type" };
            types.Items.AddRange(new object[] { "Consumables", "Stock history" });
            var print = new Button { Text = "Print…", AutoSize = true, Enabled = false };
            var link = new Button { Text = "Open part link", AutoSize = true, Visible = false };
            link.Click += delegate { Run(() => OpenUrl(Value(Selected(grid), "Part link"))); };
            var status = Caption("Select a report to view.");
            types.SelectedIndexChanged += delegate {
                grid.DataSource = null;
                print.Enabled = false;
                link.Visible = false;
                status.Text = "Loading report…";
                try
                {
                    bool consumables = types.SelectedIndex == 0;
                    var data = consumables ? LoadConsumables() : LoadStockHistory();
                    Bind(grid, data);
                    print.Enabled = data.Rows.Count > 0;
                    link.Visible = consumables && print.Enabled;
                    status.Text = print.Enabled ? "" : "This report has no records.";
                }
                catch (Exception error)
                {
                    status.Text = "Could not load report.";
                    MessageBox.Show(report, error.Message, report.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            print.Click += delegate {
                try { PrintReport(report, types.Text, (DataTable)grid.DataSource); }
                catch (Exception error) { MessageBox.Show(report, error.Message, report.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            actions.Controls.AddRange(new Control[] { Caption("Report type"), types, print, link, status });
            report.Controls.Add(grid);
            report.Controls.Add(actions);
            report.ShowDialog(this);
        }
    }

    static void PrintReport(Form owner, string title, DataTable data)
    {
        using (var document = CreateReportDocument(title, data))
        using (var dialog = new PrintDialog { Document = document, UseEXDialog = true })
        {
            if (dialog.ShowDialog(owner) == DialogResult.OK) document.Print();
        }
    }

    static PrintDocument CreateReportDocument(string title, DataTable data)
    {
        var document = new PrintDocument { DocumentName = "Parts Shed — " + title };
        document.DefaultPageSettings.Landscape = true;
        var headers = data.Columns.Cast<DataColumn>().Select(column => column.ColumnName).ToArray();
        var rows = data.DefaultView.Cast<DataRowView>().Select(row => row.Row.ItemArray.Select(value => Convert.ToString(value)).ToArray()).ToArray();
        int nextRow = 0, page = 0;
        document.BeginPrint += delegate { nextRow = 0; page = 0; };
        document.PrintPage += delegate(object sender, PrintPageEventArgs args) {
            var bounds = args.MarginBounds;
            float columnWidth = (float)bounds.Width / headers.Length;
            float bottom = bounds.Bottom - 23;
            float y = bounds.Top;
            using (var titleFont = new Font("Segoe UI", 16, FontStyle.Bold))
            using (var headerFont = new Font("Segoe UI", 8, FontStyle.Bold))
            using (var bodyFont = new Font("Segoe UI", 8))
            using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter })
            {
                args.Graphics.DrawString(title, titleFont, Brushes.Black, bounds.Left, y);
                y += 33;
                DrawReportRow(args.Graphics, headers, headerFont, format, bounds.Left, y, columnWidth, 27, Brushes.Gainsboro);
                y += 27;
                int firstOnPage = nextRow;
                while (nextRow < rows.Length)
                {
                    var row = rows[nextRow];
                    float height = row.Max(cell => args.Graphics.MeasureString(cell, bodyFont, (int)columnWidth - 8, format).Height) + 8;
                    if (y + height > bottom && nextRow > firstOnPage) break;
                    height = Math.Min(height, bottom - y);
                    DrawReportRow(args.Graphics, row, bodyFont, format, bounds.Left, y, columnWidth, height,
                        nextRow % 2 == 0 ? Brushes.White : Brushes.WhiteSmoke);
                    y += height;
                    nextRow++;
                }
                args.Graphics.DrawString("Page " + (++page), bodyFont, Brushes.Black, bounds.Left, bottom + 6);
            }
            args.HasMorePages = nextRow < rows.Length;
        };
        return document;
    }

    static void DrawReportRow(Graphics graphics, string[] values, Font font, StringFormat format,
        float x, float y, float width, float height, Brush background)
    {
        graphics.FillRectangle(background, x, y, width * values.Length, height);
        for (int i = 0; i < values.Length; i++)
            graphics.DrawString(values[i], font, Brushes.Black,
                new RectangleF(x + i * width + 4, y + 4, width - 8, height - 4), format);
    }

    static string Value(DataRow row, string column)
    {
        return row == null ? "" : Convert.ToString(row[column]);
    }

    static string Required(TextBox input, string label)
    {
        string value = input.Text.Trim();
        if (value.Length == 0) throw new InvalidOperationException("Enter " + label + ".");
        return value;
    }

    void EditEquipment(DataRow row)
    {
        TextBox name = null, make = null, model = null;
        using (var dialog = new Entry(row == null ? "Add equipment" : "Edit equipment", 255, () => {
            object[] values = { name.Text.Trim(), make.Text.Trim(), model.Text.Trim(), row == null ? 0 : row["Id"] };
            store.Write(execute => execute(row == null
                ? "INSERT dbo.Equipment (Name, Make, Model) VALUES (@p0, @p1, @p2)"
                : "UPDATE dbo.Equipment SET Name=@p0, Make=@p1, Model=@p2 WHERE Id=@p3 AND IsArchived=0", values));
            return true;
        }))
        {
            name = dialog.Input("Equipment name or unit ID (optional)", Value(row, "StoredName"), 100);
            make = dialog.Input("Make", Value(row, "Make"), 100);
            model = dialog.Input("Model", Value(row, "Model"), 100);
            if (dialog.ShowDialog(this) == DialogResult.OK) RefreshData();
        }
    }

    int EditPart(DataRow row, string scannedCode = "")
    {
        TextBox number = null, description = null, bin = null, url = null, barcode = null;
        CheckBox consumable = null;
        NumericUpDown reorder = null;
        CheckedListBox fits = null;
        int id = row == null ? 0 : (int)row["Id"];
        int savedId = id;
        using (var dialog = new Entry(row == null ? "Add part" : "Edit part", 625, () => {
            string address = url.Text.Trim();
            if (address.Length > 0 && !ValidUrl(address)) throw new InvalidOperationException("Enter an HTTP or HTTPS part link.");
            object[] values = { Required(number, "a part number"), Required(description, "a description"), bin.Text.Trim(),
                (int)reorder.Value, address, consumable.Checked, barcode.Text.Trim(), id };
            store.Write(execute => {
                int partId = id;
                if (id == 0)
                    partId = (int)execute(@"INSERT dbo.Part (Number, Description, Bin, ReorderLevel, SupplierUrl, IsConsumable, Barcode)
                        OUTPUT INSERTED.Id VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6)", values);
                else
                    if (execute(@"UPDATE dbo.Part SET Number=@p0, Description=@p1, Bin=@p2, ReorderLevel=@p3,
                        SupplierUrl=@p4, IsConsumable=@p5, Barcode=@p6 OUTPUT INSERTED.Id WHERE Id=@p7 AND IsArchived=0", values) == null)
                        throw new InvalidOperationException("This part is no longer available.");
                execute("DELETE dbo.Fitment WHERE PartId=@p0", new object[] { partId });
                foreach (Choice item in fits.CheckedItems)
                    execute("INSERT dbo.Fitment (PartId, EquipmentId) VALUES (@p0, @p1)", new object[] { partId, item.Id });
                savedId = partId;
            });
            return true;
        }))
        {
            number = dialog.Input("Part number", Value(row, "Part number"), 100);
            barcode = dialog.Input("Barcode (optional)", row == null ? scannedCode : Value(row, "Barcode"), 100);
            description = dialog.Input("Description", Value(row, "Description"), 250);
            consumable = dialog.Field("Stock classification", new CheckBox { Text = "Consumable", Checked = row != null && (bool)row["Consumable"] });
            bin = dialog.Input("Bin location", Value(row, "Bin"), 100);
            reorder = dialog.Field("Reorder level", new NumericUpDown { Maximum = int.MaxValue, Value = row == null ? 0 : (int)row["Reorder level"] });
            url = dialog.Input("Part page URL", Value(row, "Part link"), 2048);
            fits = dialog.Field("Fits equipment (select all that apply)", new CheckedListBox { Height = 126, CheckOnClick = true });
            var selected = store.Query("SELECT EquipmentId FROM dbo.Fitment WHERE PartId=@p0", id).Rows.Cast<DataRow>()
                .Select(item => (int)item[0]).ToList();
            foreach (Choice item in EquipmentChoices()) fits.Items.Add(item, selected.Contains(item.Id));
            if (dialog.ShowDialog(this) != DialogResult.OK) return 0;
            RefreshData();
            return savedId;
        }
    }

    void MoveStock(bool issue)
    {
        var pending = new BindingList<StockLine>();
        var machines = issue ? EquipmentChoices() : new List<Choice>();
        var batchFits = issue ? store.Query("SELECT EquipmentId, PartId FROM dbo.Fitment").Rows.Cast<DataRow>()
            .ToLookup(row => (int)row["PartId"], row => (int)row["EquipmentId"]) : null;
        using (var dialog = new Form { Text = issue ? "Use Stock" : "Receive Stock", Font = Font,
            Size = new Size(1000, 710), MinimumSize = new Size(750, 610), StartPosition = FormStartPosition.CenterParent })
        {
            var searchInput = new TextBox { Width = 195, AccessibleName = "Find parts", MaxLength = 250 };
            var barcodeInput = new TextBox { Width = 150, AccessibleName = "Scan barcode", MaxLength = 100 };
            var addSelected = new Button { Text = "Queue selected part", AutoSize = true };
            var newPart = new Button { Text = "Add new part", AutoSize = true, Visible = !issue };
            var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 76, Padding = new Padding(8, 6, 8, 0) };
            tools.Controls.AddRange(new Control[] { Caption("Find parts"), searchInput, Caption("Scan barcode"),
                barcodeInput, addSelected, newPart });

            var results = Grid();
            var queue = Grid();
            results.AccessibleName = "Matching parts";
            queue.AccessibleName = "Queued parts";
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(900, 490), SplitterDistance = 215 };
            split.Panel1.Controls.Add(results);
            split.Panel1.Controls.Add(new Label { Text = "Matching parts", Dock = DockStyle.Top, Height = 26, Padding = new Padding(8, 2, 0, 0) });
            split.Panel2.Controls.Add(queue);
            split.Panel2.Controls.Add(new Label { Text = "Queued parts", Dock = DockStyle.Top, Height = 26, Padding = new Padding(8, 2, 0, 0) });

            var quantity = new NumericUpDown { Minimum = 1, Maximum = int.MaxValue, Width = 90, AccessibleName = "Queued quantity" };
            var machine = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Equipment for selected line" };
            var apply = new Button { Text = "Update line", AutoSize = true };
            var remove = new Button { Text = "Remove line", AutoSize = true };
            var lineTools = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 5, 8, 0) };
            lineTools.Controls.AddRange(new Control[] { Caption("Selected line quantity"), quantity });
            if (issue) lineTools.Controls.AddRange(new Control[] { Caption("Equipment"), machine });
            lineTools.Controls.AddRange(new Control[] { apply, remove });
            var confirm = new Button { Text = issue ? "Confirm stock use" : "Confirm receipt", AutoSize = true, Enabled = false };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 5, 8, 0) };
            var status = Caption("No parts queued");
            footer.Controls.AddRange(new Control[] { confirm, cancel, status });
            dialog.CancelButton = cancel;
            dialog.Controls.AddRange(new Control[] { split, tools, lineTools, footer });
            queue.BindingContext = new BindingContext();
            queue.DataSource = pending;
            queue.Columns["PartId"].Visible = false;
            queue.Columns["PartNumber"].HeaderText = "Part number";
            queue.Columns["Equipment"].Visible = issue;

            Func<StockLine> selectedLine = () => queue.CurrentRow == null ? null : queue.CurrentRow.DataBoundItem as StockLine;
            Action syncLine = () => {
                var line = selectedLine();
                quantity.Enabled = apply.Enabled = remove.Enabled = line != null;
                quantity.Value = line == null ? 1 : line.Quantity;
                if (!issue) return;
                var choices = line == null ? new List<Choice>() : machines.Where(item => batchFits[line.PartId].Contains(item.Id)).ToList();
                choices.Insert(0, new Choice { Name = "Unassigned" });
                machine.DataSource = choices;
                machine.Enabled = line != null;
                int destinationId = line == null || line.Destination == null ? 0 : line.Destination.Id;
                machine.SelectedItem = choices.Find(item => item.Id == destinationId) ?? choices[0];
            };
            Action updateStatus = () => {
                confirm.Enabled = pending.Count != 0;
                status.Text = pending.Count == 0 ? "No parts queued" :
                    string.Format("{0} lines · {1} units", pending.Count, pending.Sum(line => (long)line.Quantity));
            };
            Action<Action> tryDialog = action => {
                try { action(); }
                catch (Exception error) { MessageBox.Show(dialog, error.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            Action<DataRow> enqueue = row => {
                int id = (int)row["Id"];
                var line = pending.FirstOrDefault(item => item.PartId == id);
                if (line == null)
                {
                    line = new StockLine { PartId = id, PartNumber = (string)row["Part number"],
                        Description = (string)row["Description"], Quantity = 1 };
                    pending.Add(line);
                }
                else
                {
                    line.Quantity = checked(line.Quantity + 1);
                    pending.ResetItem(pending.IndexOf(line));
                }
                queue.CurrentCell = queue.Rows[pending.IndexOf(line)].Cells["PartNumber"];
                syncLine();
                updateStatus();
            };

            DataTable catalog = LoadStockCatalog();
            Bind(results, catalog);
            Action filterCatalog = () => {
                string term = searchInput.Text.Trim();
                var ids = catalog.Rows.Cast<DataRow>().Where(row => new[] { "Part number", "Description", "Barcode" }
                    .Any(column => Value(row, column).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Select(row => ((int)row["Id"]).ToString()).DefaultIfEmpty("0");
                catalog.DefaultView.RowFilter = "Id IN (" + string.Join(",", ids) + ")";
                addSelected.Enabled = results.Rows.Count > 0;
            };
            Action<string> register = code => {
                int id = EditPart(null, code);
                if (id == 0) return;
                catalog = LoadStockCatalog();
                Bind(results, catalog);
                filterCatalog();
                enqueue(catalog.Rows.Cast<DataRow>().Single(row => (int)row["Id"] == id));
                barcodeInput.Clear();
                barcodeInput.Focus();
            };
            searchInput.TextChanged += delegate { filterCatalog(); };
            addSelected.Click += delegate { tryDialog(() => enqueue(Selected(results))); };
            results.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args) {
                if (args.RowIndex >= 0) tryDialog(() => enqueue(Selected(results)));
            };
            newPart.Click += delegate { tryDialog(() => register(barcodeInput.Text.Trim())); };
            barcodeInput.KeyDown += delegate(object sender, KeyEventArgs args) {
                if (args.KeyCode != Keys.Enter) return;
                args.SuppressKeyPress = true;
                string code = barcodeInput.Text.Trim();
                if (code.Length == 0) return;
                tryDialog(() => {
                    var matches = store.Query(@"SELECT TOP (1) Id, Number AS [Part number], Description FROM dbo.Part
                        WHERE IsArchived=0 AND (Barcode = @p0 OR Number = @p0)
                        ORDER BY CASE WHEN Barcode = @p0 THEN 0 ELSE 1 END, Id", code);
                    if (matches.Rows.Count > 0)
                    {
                        enqueue(matches.Rows[0]);
                        barcodeInput.Clear();
                    }
                    else if (!issue && MessageBox.Show(dialog, "No part matches " + code + ". Add it to the parts catalog?",
                        dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        register(code);
                    else
                    {
                        if (issue) MessageBox.Show(dialog, "No part matches " + code + ".", dialog.Text);
                        barcodeInput.SelectAll();
                    }
                });
            };
            queue.SelectionChanged += delegate { syncLine(); };
            apply.Click += delegate {
                var line = selectedLine();
                if (line == null) return;
                line.Quantity = (int)quantity.Value;
                if (issue) line.Destination = machine.SelectedItem as Choice;
                pending.ResetItem(pending.IndexOf(line));
                updateStatus();
            };
            remove.Click += delegate {
                var line = selectedLine();
                if (line == null) return;
                pending.Remove(line);
                syncLine();
                updateStatus();
            };
            confirm.Click += delegate {
                tryDialog(() => {
                    CommitStockBatch(pending, issue);
                    dialog.DialogResult = DialogResult.OK;
                });
            };
            syncLine();
            filterCatalog();
            dialog.Shown += delegate { barcodeInput.Focus(); };
            if (dialog.ShowDialog(this) == DialogResult.OK) RefreshData();
        }
    }

    DataTable LoadStockCatalog()
    {
        return store.Query(@"SELECT Id, Number AS [Part number], Description, Barcode FROM dbo.Part WHERE IsArchived=0 ORDER BY Number");
    }

    void CommitStockBatch(IEnumerable<StockLine> pending, bool issue)
    {
        store.Write(execute => {
            foreach (var line in pending.OrderBy(item => item.PartId))
            {
                var part = execute("SELECT Id FROM dbo.Part WITH (UPDLOCK, HOLDLOCK) WHERE Id=@p0 AND IsArchived=0", new object[] { line.PartId });
                if (part == null) throw new InvalidOperationException(line.PartNumber + " is no longer in the parts catalog.");
                object destination = null;
                if (issue)
                {
                    long onHand = (long)execute("SELECT COALESCE(SUM(CONVERT(bigint, Quantity)), 0) FROM dbo.Movement WHERE PartId=@p0",
                        new object[] { line.PartId });
                    if (line.Quantity > onHand)
                        throw new InvalidOperationException(line.PartNumber + " has only " + onHand + " units available. Update the quantity and confirm again.");
                    if (line.Destination != null && line.Destination.Id != 0)
                    {
                        destination = line.Destination.Id;
                        if (execute(@"SELECT 1 FROM dbo.Fitment f JOIN dbo.Equipment e WITH (HOLDLOCK) ON e.Id=f.EquipmentId
                            WHERE f.PartId=@p0 AND e.Id=@p1 AND e.IsArchived=0", new object[] { line.PartId, destination }) == null)
                            throw new InvalidOperationException("The selected equipment no longer fits " + line.PartNumber + ". Update the equipment and confirm again.");
                    }
                }
                execute("INSERT dbo.Movement (PartId, EquipmentId, Quantity) VALUES (@p0, @p1, @p2)",
                    new object[] { line.PartId, destination, issue ? -line.Quantity : line.Quantity });
            }
        });
    }

    void OpenSelectedLink()
    {
        tabs.SelectedIndex = 0;
        OpenUrl(Value(Selected(parts), "Part link"));
    }

    static bool ValidUrl(string value)
    {
        Uri uri;
        return Uri.TryCreate(value, UriKind.Absolute, out uri) && !string.IsNullOrEmpty(uri.Host) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    static void OpenUrl(string value)
    {
        if (!ValidUrl(value)) throw new InvalidOperationException("No valid website link is saved.");
        Process.Start(new ProcessStartInfo(value) { UseShellExecute = true });
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            string[] settings = File.ReadAllLines(SettingsPath);
            if (settings.Length != 2 || (settings[0] != "Primary" && settings[0] != "Viewer") || string.IsNullOrWhiteSpace(settings[1]))
                throw new InvalidOperationException("Run Parts Shed Setup to configure this installation.");
            string preferences = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FarmPartsInventory", "toolbar-" + settings[0] + ".txt");
            Application.Run(new Inventory(settings[1], settings[0] == "Viewer", preferences));
        }
        catch (Exception error) { MessageBox.Show(error.Message, "Parts Shed", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
