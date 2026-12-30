using FarmInventory.Shared;

namespace FarmInventory.Mobile;

public sealed partial class InventoryPage : ContentPage
{
    static readonly Color Green = Color.FromArgb("#215445");
    static readonly Color Ink = Color.FromArgb("#16372E");
    static readonly Color Muted = Color.FromArgb("#476458");
    static readonly Color Paper = Color.FromArgb("#F3F6F1");
    readonly MobileInventory inventory;
    readonly SearchBar search = new() { Placeholder = "Part number, description, barcode, or bin" };
    readonly Label status = new() { TextColor = Muted, FontSize = 13 };
    readonly VerticalStackLayout parts = new() { Spacing = 8 };
    readonly Button sync = PrimaryButton("Sync");
    readonly Button receive = SecondaryButton("Receive");
    readonly Button issue = SecondaryButton("Use stock");
    readonly Button add = SecondaryButton("Add part");
    readonly Button equipment = SecondaryButton("Equipment");
    readonly Picker equipmentFilter = new() { Title = "All equipment" };
    bool initialized;
    bool syncing;
    string? scanFilter;
    const int ResultsPerPage = 40;

    public InventoryPage(MobileInventory inventory)
    {
        this.inventory = inventory;
        Title = "Parts Shed";
        BackgroundColor = Paper;
        SafeAreaEdges = SafeAreaEdges.All;
        NavigationPage.SetHasNavigationBar(this, false);
        var settings = SecondaryButton("Settings");
        settings.Clicked += async (_, _) => await ShowSettingsAsync();
        var scan = SecondaryButton("Scan barcode");
        var reports = SecondaryButton("Reports");
        scan.Clicked += async (_, _) =>
        {
            var code = await ScanAsync(this);
            if (code is null) return;
            search.Text = code;
            scanFilter = code;
            if (equipmentFilter.SelectedIndex > 0) equipmentFilter.SelectedIndex = 0;
            RefreshParts();
        };
        sync.Clicked += async (_, _) => await SyncAsync();
        add.Clicked += async (_, _) => await ShowPartEditorAsync(null);
        equipment.Clicked += async (_, _) => await ShowEquipmentAsync();
        receive.Clicked += async (_, _) => await ShowStockAsync(false);
        issue.Clicked += async (_, _) => await ShowStockAsync(true);
        reports.Clicked += async (_, _) => await ShowReportsAsync();
        search.TextChanged += (_, _) => { scanFilter = null; RefreshParts(); };
        equipmentFilter.SelectedIndexChanged += (_, _) => RefreshParts();
        var heading = Text(Title, 19, Ink, true);
        heading.VerticalOptions = LayoutOptions.Center;
        var header = new Grid { ColumnSpacing = 10, Padding = new Thickness(14, 6),
            BackgroundColor = Paper, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(heading);
        header.Add(settings, 1);
        var body = Stack(8, status, search, Row(scan, sync), equipmentFilter, Row(equipment, reports),
            Row(add, receive, issue), parts);
        body.Padding = new Thickness(14, 4, 14, 16);
        var view = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        view.Add(header);
        view.Add(new ScrollView { Content = body }, 0, 1);
        Content = view;
        Refresh();
    }

    View CreatePartCard(PartSnapshot part)
    {
        var name = Text(part.Number + "  " + part.Description, 16, Ink, true);
        var detail = Text(string.IsNullOrWhiteSpace(part.Bin) ? "No bin assigned" : "Bin " + part.Bin, 13, Muted);
        var count = Text(part.OnHand.ToString("N0"), 17, Green, true);
        var layout = new Grid { ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        layout.Add(Stack(3, name, detail));
        layout.Add(count, 1);
        var card = Card(layout);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await ShowPartAsync(part);
        card.GestureRecognizers.Add(tap);
        return card;
    }

    void ShowPartResults(PartSnapshot[] matches)
    {
        parts.Children.Clear();
        if (matches.Length == 0)
        {
            parts.Children.Add(Text(scanFilter is null ? "No matching parts." : $"No part matches {scanFilter}.", 14, Muted));
            return;
        }
        int displayed = 0;
        var more = SecondaryButton("Show more parts");
        void AddPage()
        {
            parts.Children.Remove(more);
            int end = Math.Min(displayed + ResultsPerPage, matches.Length);
            for (; displayed < end; displayed++) parts.Children.Add(CreatePartCard(matches[displayed]));
            if (displayed < matches.Length) parts.Children.Add(more);
        }
        more.Clicked += (_, _) => AddPage();
        AddPage();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
        if (initialized) { Refresh(); return; }
        initialized = true;
        try
        {
            await inventory.LoadCacheAsync();
            Refresh();
            if (await inventory.ProfileAsync() is not null) await SyncAsync();
        }
        catch (Exception error) { status.Text = error.Message; }
#if ANDROID && !PARTS_SHED_STORE
        await CheckForMobileUpdateAsync(this, false);
#endif
    }

    protected override void OnDisappearing()
    {
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
        base.OnDisappearing();
    }

    void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs args) =>
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            Refresh();
            if (args.NetworkAccess == NetworkAccess.None || syncing) return;
            try
            {
                if (await inventory.ProfileAsync() is not null) await SyncAsync();
            }
            catch (Exception error) { status.Text = error.Message; }
        });

    async Task SyncAsync()
    {
        if (syncing) return;
        syncing = true;
        sync.IsEnabled = false;
        try
        {
            if (await inventory.ProfileAsync() is null) { await ShowSettingsAsync(); return; }
            status.Text = "Syncing inventory…";
            await inventory.SyncAsync();
            Refresh();
        }
        catch (Exception error)
        {
            Refresh();
            status.Text += "\nSync failed. " + error.Message;
        }
        finally { syncing = false; sync.IsEnabled = true; }
    }

    void Refresh()
    {
        var selected = equipmentFilter.SelectedIndex;
        var machines = inventory.Snapshot?.Equipment ?? [];
        equipmentFilter.ItemsSource = new[] { "All equipment" }.Concat(machines.Select(item => item.DisplayName)).ToList();
        equipmentFilter.SelectedIndex = selected >= 0 && selected <= machines.Length ? selected : 0;
        var current = inventory.Snapshot;
        status.Text = current is null ? "Set up a server and sync to view inventory."
            : $"Last synced {current.CapturedAtUtc.ToLocalTime():g} · {inventory.CachedSource}" +
              (inventory.CanEdit ? "\nEditor access verified at last sync" : "\nRead-only copy");
        add.IsEnabled = receive.IsEnabled = issue.IsEnabled = inventory.CanEdit;
        RefreshParts();
    }

    void RefreshParts()
    {
        var current = inventory.Snapshot;
        if (current is null) { parts.Children.Clear(); return; }
        var term = search.Text?.Trim() ?? "";
        IEnumerable<PartSnapshot> matches = scanFilter is null
            ? current.Parts.Where(part => Matches(part, term))
            : FindBarcode(current.Parts, scanFilter);
        if (equipmentFilter.SelectedIndex > 0 && equipmentFilter.SelectedIndex <= current.Equipment.Length)
        {
            int equipmentId = current.Equipment[equipmentFilter.SelectedIndex - 1].Id;
            var compatible = current.Fitments.Where(item => item.EquipmentId == equipmentId).Select(item => item.PartId).ToHashSet();
            matches = matches.Where(part => compatible.Contains(part.Id));
        }
        ShowPartResults(matches.ToArray());
    }

    internal static bool Matches(PartSnapshot part, string term) =>
        new[] { part.Number, part.Description, part.Barcode, part.Bin }.Any(value => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    internal static PartSnapshot[] FindBarcode(IEnumerable<PartSnapshot> catalog, string code)
    {
        var exact = catalog.FirstOrDefault(part => string.Equals(part.Barcode, code, StringComparison.OrdinalIgnoreCase));
        return exact is not null ? [exact] : catalog.Where(part => string.Equals(part.Number, code, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    async Task ShowSettingsAsync()
    {
        try
        {
            var profile = await inventory.ProfileAsync();
            var address = Input(profile?.Address, "https://server:5443", Keyboard.Url);
            var key = Input(null, profile is null ? "Server access key" : "Leave blank to keep your saved key");
            key.IsPassword = true;
            var message = Text("", 13, Muted);
            var save = PrimaryButton("Save and sync");
            var scan = SecondaryButton("Scan pairing QR");
            var page = FormPage("Settings", scan, Field("Server address", address), Field("Access key", key), save, message);
#if ANDROID && !PARTS_SHED_STORE
            var update = SecondaryButton("Check GitHub for updates");
            update.Clicked += async (_, _) => await CheckForMobileUpdateAsync(page, true);
            ((VerticalStackLayout)((ScrollView)page.Content).Content).Children.Add(update);
#endif
            scan.Clicked += async (_, _) =>
            {
                if (await ScanAsync(page) is not string code) return;
                try
                {
                    var pairing = PairingProfile.Parse(code);
                    address.Text = pairing.Address;
                    key.Text = pairing.AccessKey;
                    message.Text = "Pairing details loaded. Tap Save and sync to connect.";
                }
                catch (FormatException error) { message.Text = error.Message; }
            };
            save.Clicked += async (_, _) =>
            {
                save.IsEnabled = false;
                try
                {
                    await inventory.SaveProfileAsync(address.Text ?? "", string.IsNullOrWhiteSpace(key.Text) ? profile?.AccessKey ?? "" : key.Text);
                    message.Text = "Syncing…";
                    await inventory.SyncAsync();
                    await page.Navigation.PopAsync();
                }
                catch (Exception error) { message.Text = error.Message; Refresh(); }
                finally { save.IsEnabled = true; }
            };
            await Navigation.PushAsync(page);
        }
        catch (Exception error) { await ErrorAsync(this, error); }
    }

    async Task ShowPartAsync(PartSnapshot part)
    {
        var details = new List<View>
        {
            Text(part.Description, 23, Ink, true),
            Text($"Part {part.Number}", 15, Muted),
            Text($"{part.OnHand:N0} on hand · Reorder level {part.ReorderLevel:N0}", 17, Green, true),
            Text($"Bin: {(part.Bin.Length == 0 ? "Unassigned" : part.Bin)}\nBarcode: {(part.Barcode.Length == 0 ? "Unassigned" : part.Barcode)}\nConsumable: {(part.IsConsumable ? "Yes" : "No")}", 15, Ink),
            Text("Fits equipment", 16, Ink, true)
        };
        var compatible = Compatible(part.Id);
        details.Add(Text(compatible.Count == 0 ? "No equipment assigned." : string.Join("\n", compatible.Select(item => item.DisplayName)), 15, Muted));
        if (Uri.TryCreate(part.SupplierUrl, UriKind.Absolute, out var link) && link.Scheme is "http" or "https")
        {
            var button = SecondaryButton("Open part page");
            button.Clicked += async (_, _) =>
            {
                try { await Launcher.Default.OpenAsync(link); }
                catch (Exception error) { await ErrorAsync(this, error); }
            };
            details.Add(button);
        }
        var page = FormPage("Part details", details.ToArray());
        if (inventory.CanEdit)
        {
            var edit = PrimaryButton("Edit part");
            var archive = SecondaryButton("Remove part");
            edit.Clicked += async (_, _) => { await page.Navigation.PopAsync(); await ShowPartEditorAsync(part); };
            archive.Clicked += async (_, _) => await ArchiveAsync(page, archive, $"parts/{part.Id}", part.Number);
            ((VerticalStackLayout)((ScrollView)page.Content).Content).Children.Add(Row(edit, archive));
        }
        await Navigation.PushAsync(page);
    }

    List<EquipmentSnapshot> Compatible(int partId)
    {
        var snapshot = inventory.Snapshot;
        if (snapshot is null) return [];
        var ids = snapshot.Fitments.Where(link => link.PartId == partId).Select(link => link.EquipmentId).ToHashSet();
        return snapshot.Equipment.Where(item => ids.Contains(item.Id)).ToList();
    }

    async Task ArchiveAsync(ContentPage page, Button action, string path, string displayName)
    {
        if (!await page.DisplayAlertAsync("Remove from active inventory?", $"{displayName} will be archived. Stock history will be kept.", "Remove", "Cancel")) return;
        await ApplyAsync(page, action, () => inventory.ArchiveAsync(path));
    }

    async Task ApplyAsync(ContentPage page, Button action, Func<Task> change)
    {
        action.IsEnabled = false;
        try { await change(); await page.Navigation.PopAsync(); }
        catch (SavedChangeException error) { await ErrorAsync(page, error); await page.Navigation.PopAsync(); }
        catch (Exception error) { await ErrorAsync(page, error); }
        finally { action.IsEnabled = true; Refresh(); }
    }

    static Button PrimaryButton(string text) => new() { Text = text, BackgroundColor = Green, TextColor = Colors.White, CornerRadius = 10, MinimumHeightRequest = 46 };
    static Button SecondaryButton(string text) => new() { Text = text, BackgroundColor = Color.FromArgb("#DFEAE1"), TextColor = Ink, CornerRadius = 10, MinimumHeightRequest = 46 };
    static Label Text(string text, double size, Color color, bool bold = false) => new() { Text = text, FontSize = size, TextColor = color, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None };
    static Entry Input(string? text, string placeholder = "", Keyboard? keyboard = null) => new() { Text = text, Placeholder = placeholder, Keyboard = keyboard ?? Keyboard.Text, TextColor = Ink };
    static Border Card(View content) => new() { Content = content, BackgroundColor = Colors.White,
        Stroke = Color.FromArgb("#DBE5DB"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 }, Padding = 12 };
    static VerticalStackLayout Stack(double spacing, params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = spacing };
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }
    static Grid Row(params View[] children)
    {
        var row = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < children.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            row.Add(children[i], i);
        }
        return row;
    }
    static View Field(string title, View input) => Stack(2, Text(title, 13, Muted, true), input);
    static ContentPage FormPage(string title, params View[] children)
    {
        var body = Stack(12, children);
        body.Padding = new Thickness(16);
        return new ContentPage { Title = title, SafeAreaEdges = SafeAreaEdges.All,
            BackgroundColor = Paper, Content = new ScrollView { Content = body } };
    }
    static Task ErrorAsync(Page owner, Exception error) => owner.DisplayAlertAsync("Parts Shed", error.Message, "OK");
}
