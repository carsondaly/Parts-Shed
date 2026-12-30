using FarmInventory.Shared;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace FarmInventory.Mobile;

public sealed partial class InventoryPage : ContentPage
{
    static readonly Color Green = Color.FromArgb("#14523E");
    static readonly Color Ink = Color.FromArgb("#12322A");
    static readonly Color Muted = Color.FromArgb("#5D6F65");
    static readonly Color Paper = Color.FromArgb("#FBF8EF");
    static readonly Color Line = Color.FromArgb("#E7E0CF");
    static readonly Color Accent = Color.FromArgb("#E7EFE7");
    static readonly Color Warn = Color.FromArgb("#8A5300");
    static readonly Color WarnBg = Color.FromArgb("#FBE9C6");
    readonly MobileInventory inventory;
    readonly SearchBar search = new() { Placeholder = "Part number, description, barcode, or bin" };
    readonly Label status = new() { TextColor = Muted, FontSize = 13, LineHeight = 1.2 };
    readonly VerticalStackLayout parts = new() { Spacing = 10 };
    readonly Label partsHeading = Text("Parts", 15, Ink, true);
    readonly Button sync = CompactButton("Sync");
    readonly Button receive = CompactButton("Receive");
    readonly Button issue = PrimaryCompactButton("Use stock");
    readonly Button add = CompactButton("Add part");
    readonly Button equipment = CompactButton("Equipment");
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
        search.BackgroundColor = Colors.White;
        search.TextColor = Ink;
        search.PlaceholderColor = Muted;
        search.FontSize = 15;
        search.MinimumHeightRequest = 48;
        equipmentFilter.TextColor = Ink;
        equipmentFilter.FontSize = 14;
        equipmentFilter.BackgroundColor = Colors.Transparent;

        var settings = CompactButton("Settings");
        settings.Clicked += async (_, _) => await ShowSettingsAsync();
        var scan = SecondaryButton("Scan");
        scan.Clicked += async (_, _) => await ScanAndSearchAsync();
        sync.Clicked += async (_, _) => await SyncAsync();
        add.Clicked += async (_, _) => await ShowPartEditorAsync(null);
        equipment.Clicked += async (_, _) => await ShowEquipmentAsync();
        receive.Clicked += async (_, _) => await ShowStockAsync(false);
        issue.Clicked += async (_, _) => await ShowStockAsync(true);
        search.TextChanged += (_, _) => { scanFilter = null; RefreshParts(); };
        equipmentFilter.SelectedIndexChanged += (_, _) => RefreshParts();

        var heading = Text(Title, 22, Ink, true);
        heading.LineBreakMode = LineBreakMode.TailTruncation;
        heading.VerticalOptions = LayoutOptions.Center;
        var mark = new Image { Source = "shed_mark.png", WidthRequest = 30, HeightRequest = 30, Aspect = Aspect.AspectFit, VerticalOptions = LayoutOptions.Center };
        var headingRow = new HorizontalStackLayout { Spacing = 8, Children = { mark, heading } };
        var titleRow = new Grid { ColumnSpacing = 10,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        titleRow.Add(headingRow);
        titleRow.Add(settings, 1);
        sync.VerticalOptions = LayoutOptions.Start;
        var statusRow = new Grid { ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        statusRow.Add(status);
        statusRow.Add(sync, 1);
        var header = Stack(4, titleRow, statusRow);
        header.Padding = new Thickness(16, 8, 16, 4);
        header.BackgroundColor = Paper;

        var searchRow = new Grid { ColumnSpacing = 8, Padding = new Thickness(16, 4, 16, 8),
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        searchRow.Add(search);
        searchRow.Add(scan, 1);

        var actions = new HorizontalStackLayout { Spacing = 8, Children = { issue, receive, add, equipment } };
        var actionScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = actions };
        var filterCard = Card(equipmentFilter);
        filterCard.Padding = new Thickness(8, 0);
        var body = Stack(10, filterCard, actionScroll, partsHeading, parts);
        body.Padding = new Thickness(16, 0, 16, 16);

        var view = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        view.Add(header);
        view.Add(searchRow, 0, 1);
        view.Add(new ScrollView { Content = body }, 0, 2);
        Content = view;
        Refresh();
    }

    async Task ScanAndSearchAsync()
    {
        var code = await ScanAsync(this);
        if (code is null) return;
        search.Text = code;
        scanFilter = code;
        if (equipmentFilter.SelectedIndex > 0) equipmentFilter.SelectedIndex = 0;
        RefreshParts();
    }

    View CreatePartCard(PartSnapshot part)
    {
        var low = part.OnHand <= part.ReorderLevel;
        var number = Text(part.Number, 16, Ink, true);
        number.LineBreakMode = LineBreakMode.TailTruncation;
        var description = Text(part.Description, 14, Ink);
        description.MaxLines = 2;
        description.LineBreakMode = LineBreakMode.TailTruncation;
        var info = new List<string> { string.IsNullOrWhiteSpace(part.Bin) ? "No bin" : "Bin " + part.Bin };
        var fits = inventory.Snapshot?.Fitments.Count(item => item.PartId == part.Id) ?? 0;
        if (fits > 0) info.Add(fits == 1 ? "Fits 1 machine" : $"Fits {fits} machines");
        var left = Stack(3, number, description, Text(string.Join(" · ", info), 13, Muted));
        if (low) left.Children.Add(Badge("Reorder", Warn, WarnBg));
        var count = Text(part.OnHand.ToString("N0"), 20, low ? Warn : Green, true);
        count.HorizontalTextAlignment = TextAlignment.End;
        var caption = Text("on hand", 11, Muted);
        caption.HorizontalTextAlignment = TextAlignment.End;
        var right = Stack(0, count, caption);
        right.HorizontalOptions = LayoutOptions.End;
        right.VerticalOptions = LayoutOptions.Start;
        var layout = new Grid { ColumnSpacing = 12,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        layout.Add(left);
        layout.Add(right, 1);
        var card = Card(layout);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await ShowPartAsync(part);
        card.GestureRecognizers.Add(tap);
        return card;
    }

    void ShowPartResults(PartSnapshot[] matches)
    {
        parts.Children.Clear();
        partsHeading.Text = matches.Length == 0 ? "Parts" : $"Parts ({matches.Length:N0})";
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
        try { await inventory.LoadCacheAsync(); }
        catch (Exception) { }
        Refresh();
        try
        {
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
            status.Text = "Sync failed. " + error.Message;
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
        status.Text = current is null
            ? "Not synced yet. Open Settings to bind."
            : $"Synced {current.CapturedAtUtc.ToLocalTime():g} · {(inventory.CanEdit ? "Editing enabled" : "Lookup only")}";
        add.IsEnabled = receive.IsEnabled = issue.IsEnabled = inventory.CanEdit;
        RefreshParts();
    }

    void RefreshParts()
    {
        var current = inventory.Snapshot;
        if (current is null) { parts.Children.Clear(); partsHeading.Text = "Parts"; return; }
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
            var message = Text("", 13, Muted);
            var bound = Text(profile is null ? "Not bound to a server computer." : "Bound to " + profile.Address, 15, Ink, true);
            var bind = PrimaryButton("Mobile pairing");
            var paste = SecondaryButton("Paste pairing code");
            var bindHint = Text("On the server computer, open Parts Shed, then Settings → Bind phone. Show that QR code and scan it here. If you copied the code instead, tap Paste pairing code.", 13, Muted);
            var address = Input(profile?.Address, "https://server:5443", Keyboard.Url);
            var key = Input(null, profile is null ? "Server access key" : "Leave blank to keep your saved key");
            key.IsPassword = true;
            var save = SecondaryButton("Save and sync");
            var page = FormPage("Settings", out var body, message,
                Card(Stack(8, Text("Server mode", 16, Ink, true), bound, bind, paste, bindHint)),
                Card(Stack(8, Text("Or enter the details", 15, Ink, true),
                    Field("Server address", address), Field("Access key", key), save)));
#if ANDROID && !PARTS_SHED_STORE
            var update = SecondaryButton("Check GitHub for updates");
            update.Clicked += async (_, _) => await CheckForMobileUpdateAsync(page, true);
            body.Children.Add(update);
#endif
            async Task ApplyPairingAsync(string pairingCode, Button trigger)
            {
                trigger.IsEnabled = false;
                try
                {
                    var pairing = PairingProfile.Parse(pairingCode);
                    message.Text = "Binding to " + pairing.Address + "…";
                    await inventory.SaveProfileAsync(pairing.Address, pairing.EditKey ?? pairing.AccessKey);
                    await inventory.SyncAsync();
                    Refresh();
                    await page.Navigation.PopAsync();
                }
                catch (Exception error) { message.Text = error.Message; }
                finally { trigger.IsEnabled = true; }
            }
            bind.Clicked += async (_, _) =>
            {
                if (await ScanAsync(page) is string code) await ApplyPairingAsync(code, bind);
            };
            paste.Clicked += async (_, _) =>
            {
                try
                {
                    var code = (await Clipboard.Default.GetTextAsync())?.Trim();
                    if (string.IsNullOrEmpty(code))
                    {
                        message.Text = "No pairing code is in the clipboard. Tap Copy code on the computer first.";
                        return;
                    }
                    await ApplyPairingAsync(code, paste);
                }
                catch (Exception error) { message.Text = error.Message; }
            };
            save.Clicked += async (_, _) =>
            {
                save.IsEnabled = false;
                try
                {
                    await inventory.SaveProfileAsync(address.Text ?? "", string.IsNullOrWhiteSpace(key.Text) ? profile?.AccessKey ?? "" : key.Text);
                    message.Text = "Syncing…";
                    await inventory.SyncAsync();
                    Refresh();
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
        var low = part.OnHand <= part.ReorderLevel;
        var stock = Stack(2, Text("On hand", 13, Muted, true),
            Text(part.OnHand.ToString("N0"), 34, low ? Warn : Green, true),
            Text($"Reorder level {part.ReorderLevel:N0}", 14, Muted));
        if (low) stock.Children.Add(Badge("Reorder", Warn, WarnBg));
        var details = new List<View>
        {
            Text("Part " + part.Number, 13, Muted, true),
            Text(part.Description, 22, Ink, true),
            Card(stock)
        };
        if (inventory.CanEdit)
        {
            var use = PrimaryButton("Use stock");
            var receive = SecondaryButton("Receive stock");
            use.Clicked += async (_, _) => { await Navigation.PopAsync(); await ShowStockAsync(true, part); };
            receive.Clicked += async (_, _) => { await Navigation.PopAsync(); await ShowStockAsync(false, part); };
            details.Add(Stack(8, use, receive));
        }
        details.Add(Card(Stack(8,
            DetailRow("Bin", part.Bin.Length == 0 ? "Unassigned" : part.Bin),
            DetailRow("Barcode", part.Barcode.Length == 0 ? "Unassigned" : part.Barcode),
            DetailRow("Consumable", part.IsConsumable ? "Yes" : "No"))));
        var compatible = Compatible(part.Id);
        var fits = Stack(8, Text("Fits equipment", 16, Ink, true));
        if (compatible.Count == 0) fits.Children.Add(Text("No equipment assigned.", 14, Muted));
        else foreach (var item in compatible) fits.Children.Add(Card(Text(item.DisplayName, 15, Ink, true)));
        details.Add(fits);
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
        var page = FormPage("Part details", out var body, details.ToArray());
        if (inventory.CanEdit)
        {
            var edit = SecondaryButton("Edit part");
            var archive = SecondaryButton("Remove part");
            edit.Clicked += async (_, _) => { await page.Navigation.PopAsync(); await ShowPartEditorAsync(part); };
            archive.Clicked += async (_, _) => await ArchiveAsync(page, archive, $"parts/{part.Id}", part.Number);
            body.Children.Add(Stack(8, edit, archive));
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

    static Button PrimaryButton(string text) => new() { Text = text, BackgroundColor = Green, TextColor = Colors.White,
        CornerRadius = 12, MinimumHeightRequest = 48, FontSize = 15, FontAttributes = FontAttributes.Bold, Padding = new Thickness(16, 0) };
    static Button SecondaryButton(string text) => new() { Text = text, BackgroundColor = Colors.White, TextColor = Ink,
        BorderColor = Line, BorderWidth = 1, CornerRadius = 12, MinimumHeightRequest = 48, FontSize = 15, Padding = new Thickness(16, 0) };
    static Button CompactButton(string text) => new() { Text = text, BackgroundColor = Colors.White, TextColor = Ink,
        BorderColor = Line, BorderWidth = 1, CornerRadius = 20, MinimumHeightRequest = 40, FontSize = 13, Padding = new Thickness(14, 0) };
    static Button PrimaryCompactButton(string text) => new() { Text = text, BackgroundColor = Green, TextColor = Colors.White,
        CornerRadius = 20, MinimumHeightRequest = 40, FontSize = 13, FontAttributes = FontAttributes.Bold, Padding = new Thickness(16, 0) };
    static Label Text(string text, double size, Color color, bool bold = false) => new() { Text = text, FontSize = size, TextColor = color, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None };
    static Entry Input(string? text, string placeholder = "", Keyboard? keyboard = null) => new() { Text = text, Placeholder = placeholder, Keyboard = keyboard ?? Keyboard.Text, TextColor = Ink, PlaceholderColor = Muted, FontSize = 15 };
    static Border Card(View content) => new() { Content = content, BackgroundColor = Colors.White,
        Stroke = Line, StrokeThickness = 1, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 }, Padding = 14 };
    static Border Badge(string text, Color textColor, Color background) => new()
    {
        Content = new Label { Text = text, TextColor = textColor, FontSize = 11, FontAttributes = FontAttributes.Bold },
        BackgroundColor = background, StrokeThickness = 0, Padding = new Thickness(8, 3),
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
        HorizontalOptions = LayoutOptions.Start
    };
    static View DetailRow(string title, string value)
    {
        var row = new Grid { ColumnSpacing = 12,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        row.Add(Text(title, 14, Muted));
        row.Add(Text(value, 14, Ink), 1);
        return row;
    }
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
    static ContentPage FormPage(string title, params View[] children) => FormPage(title, out _, children);

    static ContentPage FormPage(string title, out VerticalStackLayout body, params View[] children)
    {
        body = Stack(12, children);
        body.Padding = new Thickness(16);
        var page = new ContentPage { Title = title, BackgroundColor = Paper };
        page.Content = SubPageFrame(page, new ScrollView { Content = body });
        return page;
    }

    internal static Grid SubPageFrame(ContentPage page, View body)
    {
        var back = SecondaryButton("Back");
        back.Clicked += async (_, _) =>
        {
            if (page.Navigation.NavigationStack.LastOrDefault() == page)
                await page.Navigation.PopAsync();
        };
        return PageFrame(page, back, body, true);
    }

    static Grid PageFrame(ContentPage page, View action, View body, bool actionFirst)
    {
        page.SafeAreaEdges = SafeAreaEdges.All;
        NavigationPage.SetHasNavigationBar(page, false);
        var heading = Text(page.Title ?? "", 19, Ink, true);
        heading.VerticalOptions = LayoutOptions.Center;
        var header = new Grid {
            ColumnSpacing = 10, Padding = new Thickness(14, 6), BackgroundColor = Paper,
            ColumnDefinitions = {
                new ColumnDefinition(actionFirst ? GridLength.Auto : GridLength.Star),
                new ColumnDefinition(actionFirst ? GridLength.Star : GridLength.Auto)
            }
        };
        header.Add(heading, actionFirst ? 1 : 0);
        header.Add(action, actionFirst ? 0 : 1);
        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        layout.Add(header);
        layout.Add(body, 0, 1);
        return layout;
    }
    static Task ErrorAsync(Page owner, Exception error) => owner.DisplayAlertAsync("Parts Shed", error.Message, "OK");
}
