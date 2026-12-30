using FarmInventory.Shared;

namespace FarmInventory.Mobile;

public sealed partial class InventoryPage
{
    async Task ShowStockAsync(bool outgoing, PartSnapshot? initial = null)
    {
        var queue = new List<StockLine>();
        if (initial is not null) queue.Add(new StockLine(initial.Id, 1, null));
        var requestId = Guid.NewGuid();
        var awaitingRetry = false;
        var busy = false;
        var searchBox = new SearchBar { Placeholder = "Find a part to add", BackgroundColor = Colors.White, TextColor = Ink, PlaceholderColor = Muted, FontSize = 15 };
        var found = Stack(4);
        var lines = Stack(8);
        var scan = SecondaryButton("Scan barcode");
        var create = SecondaryButton("Add new part");
        create.IsVisible = !outgoing;
        var confirm = PrimaryButton(outgoing ? "Confirm stock use" : "Confirm receipt");
        var hint = Text("", 14, Muted);
        var body = Stack(10,
            Text(outgoing ? "Add the parts you are pulling, set each quantity, then confirm." : "Add the parts you received, set each quantity, then confirm.",
                13, Muted),
            Stack(8, scan, create), searchBox, found, Text("Queued parts", 16, Ink, true), lines, hint);
        body.Padding = new Thickness(16, 12, 16, 16);
        var footer = new Grid { Padding = new Thickness(16, 8, 16, 12), BackgroundColor = Paper };
        footer.Add(confirm);
        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(new ScrollView { Content = body });
        layout.Add(footer, 0, 1);
        var page = new ContentPage { Title = outgoing ? "Use stock" : "Receive stock", SafeAreaEdges = SafeAreaEdges.All,
            BackgroundColor = Paper };
        page.Content = SubPageFrame(page, layout);

        void Render()
        {
            lines.Children.Clear();
            foreach (var line in queue)
            {
                var part = inventory.Snapshot?.Parts.FirstOrDefault(item => item.Id == line.PartId);
                var machine = inventory.Snapshot?.Equipment.FirstOrDefault(item => item.Id == line.EquipmentId);
                var label = Text(part?.Number ?? $"Part {line.PartId}", 16, Ink, true);
                var detail = Text(part?.Description ?? "", 13, Muted);
                var quantity = Text($"{line.Quantity:N0} unit{(line.Quantity == 1 ? "" : "s")}", 15, Green, true);
                var edit = SecondaryButton("Edit");
                var remove = SecondaryButton("Remove");
                edit.IsEnabled = remove.IsEnabled = !busy && !awaitingRetry;
                edit.Clicked += async (_, _) => await EditLineAsync(line);
                remove.Clicked += (_, _) => { queue.Remove(line); Render(); };
                var content = Stack(4, label, detail, quantity);
                if (machine is not null) content.Children.Add(Text("For " + machine.DisplayName, 14, Ink));
                content.Children.Add(Row(edit, remove));
                lines.Children.Add(Card(content));
            }
            hint.Text = queue.Count == 0 ? "Search or scan parts to start the batch."
                : $"{queue.Count} line{(queue.Count == 1 ? "" : "s")} · {queue.Sum(line => (long)line.Quantity):N0} units";
            if (awaitingRetry) hint.Text += "\nThe last attempt could not be confirmed. Retry this same batch after reconnecting.";
            confirm.Text = awaitingRetry ? "Retry this batch" : outgoing ? "Confirm stock use" : "Confirm receipt";
            confirm.IsEnabled = queue.Count > 0 && !busy;
            searchBox.IsEnabled = scan.IsEnabled = create.IsEnabled = !busy && !awaitingRetry;
            RenderSearch();
        }

        void RenderSearch()
        {
            found.Children.Clear();
            if (busy || awaitingRetry) return;
            var term = searchBox.Text?.Trim() ?? "";
            var parts = inventory.Snapshot?.Parts ?? [];
            var matching = parts.Where(part => Matches(part, term)).Take(9).ToArray();
            if (term.Length > 0 || queue.Count == 0)
            {
                foreach (var part in matching.Take(8))
                {
                    var item = SecondaryButton($"{part.Number} · {part.Description}");
                    item.Clicked += (_, _) => QueuePart(part);
                    found.Children.Add(item);
                }
                if (matching.Length > 8) found.Children.Add(Text("Refine the search to see more parts.", 13, Muted));
                if (matching.Length == 0 && term.Length > 0) found.Children.Add(Text("No matching parts.", 13, Muted));
            }
        }

        void QueuePart(PartSnapshot part)
        {
            var index = queue.FindIndex(line => line.PartId == part.Id);
            if (index < 0) queue.Add(new StockLine(part.Id, 1, null));
            else if (queue[index].Quantity < int.MaxValue) queue[index] = queue[index] with { Quantity = queue[index].Quantity + 1 };
            searchBox.Text = "";
            Render();
        }

        async Task EditLineAsync(StockLine line)
        {
            var amount = Input(line.Quantity.ToString(), keyboard: Keyboard.Numeric);
            var machines = Compatible(line.PartId);
            var destination = new Picker { Title = "Unassigned", TextColor = Ink, BackgroundColor = Colors.White };
            destination.ItemsSource = new[] { "Unassigned" }.Concat(machines.Select(item => item.DisplayName)).ToList();
            var current = machines.FindIndex(item => item.Id == line.EquipmentId);
            destination.SelectedIndex = current + 1;
            var update = PrimaryButton("Update line");
            var equipmentField = Field("Equipment", destination);
            equipmentField.IsVisible = outgoing;
            var editor = FormPage("Edit stock line", Field("Quantity", amount), equipmentField, update);
            update.Clicked += async (_, _) =>
            {
                if (!int.TryParse(amount.Text, out var quantity) || quantity < 1)
                {
                    await ErrorAsync(editor, new InvalidOperationException("Enter a positive whole quantity."));
                    return;
                }
                queue[queue.IndexOf(line)] = line with { Quantity = quantity, EquipmentId = destination.SelectedIndex > 0 ? machines[destination.SelectedIndex - 1].Id : null };
                await editor.Navigation.PopAsync();
                Render();
            };
            await page.Navigation.PushAsync(editor);
        }

        scan.Clicked += async (_, _) =>
        {
            if (await ScanAsync(page) is not string barcode) return;
            var match = FindBarcode(inventory.Snapshot?.Parts ?? [], barcode).FirstOrDefault();
            if (match is not null) { QueuePart(match); return; }
            if (!outgoing && await page.DisplayAlertAsync("Part not found", $"Add {barcode} to the catalog?", "Add part", "Cancel"))
                await ShowPartEditorAsync(null, barcode, QueuePart);
            else if (outgoing) await page.DisplayAlertAsync("Part not found", $"No part matches {barcode}.", "OK");
        };
        create.Clicked += async (_, _) => await ShowPartEditorAsync(null, onCreated: QueuePart);
        searchBox.TextChanged += (_, _) => RenderSearch();
        confirm.Clicked += async (_, _) =>
        {
            if (busy || queue.Count == 0) return;
            busy = true;
            Render();
            try
            {
                if (!inventory.CanEdit) await inventory.SyncAsync();
                await inventory.ChangeAsync(HttpMethod.Post, "stock", new StockBatch(requestId, outgoing, queue.ToArray()), InventoryJson.Default.StockBatch);
                await page.Navigation.PopAsync();
            }
            catch (SavedChangeException error) { await ErrorAsync(page, error); await page.Navigation.PopAsync(); }
            catch (Exception error)
            {
                if (error is HttpRequestException or TaskCanceledException) awaitingRetry = true;
                if (error is InventoryRejectedException)
                {
                    awaitingRetry = false;
                    requestId = Guid.NewGuid();
                }
                await ErrorAsync(page, error);
            }
            finally { busy = false; Render(); Refresh(); }
        };
        Render();
        await Navigation.PushAsync(page);
    }
}
