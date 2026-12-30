using FarmInventory.Shared;

namespace FarmInventory.Mobile;

public sealed partial class InventoryPage
{
    async Task ShowPartEditorAsync(PartSnapshot? part, string? newBarcode = null, Action<PartSnapshot>? onCreated = null)
    {
        var number = Input(part?.Number);
        var description = Input(part?.Description);
        var barcode = Input(part?.Barcode ?? newBarcode);
        var scan = SecondaryButton("Scan barcode");
        var bin = Input(part?.Bin);
        var level = Input(part?.ReorderLevel.ToString() ?? "0", keyboard: Keyboard.Numeric);
        var link = Input(part?.SupplierUrl, keyboard: Keyboard.Url);
        var consumable = new Switch { IsToggled = part?.IsConsumable ?? false };
        var selected = part is null ? new HashSet<int>() : Compatible(part.Id).Select(item => item.Id).ToHashSet();
        var equipmentList = Stack(1);
        foreach (var machine in inventory.Snapshot?.Equipment ?? [])
        {
            var check = new CheckBox { IsChecked = selected.Contains(machine.Id), Color = Green };
            var label = Text(machine.DisplayName, 15, Ink);
            label.VerticalOptions = LayoutOptions.Center;
            var option = new HorizontalStackLayout { Children = { check, label } };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => check.IsChecked = !check.IsChecked;
            label.GestureRecognizers.Add(tap);
            check.CheckedChanged += (_, args) =>
            {
                if (args.Value) selected.Add(machine.Id); else selected.Remove(machine.Id);
            };
            equipmentList.Children.Add(option);
        }
        if (equipmentList.Children.Count == 0) equipmentList.Children.Add(Text("No equipment to assign.", 14, Muted));
        var save = PrimaryButton("Save part");
        var page = FormPage(part is null ? "Add part" : "Edit part",
            Field("Part number", number), Field("Description", description), Field("Barcode", barcode), scan,
            Field("Bin location", bin), Field("Reorder level", level), Field("Part page link", link),
            Field("Consumable", consumable), Field("Fits equipment", equipmentList), save);
        scan.Clicked += async (_, _) =>
        {
            if (await ScanAsync(page) is string value) barcode.Text = value;
        };
        save.Clicked += async (_, _) =>
        {
            if (!int.TryParse(level.Text, out var minimum) || minimum < 0)
            {
                await ErrorAsync(page, new InvalidOperationException("Enter a non-negative reorder level."));
                return;
            }
            var change = new PartChange(number.Text ?? "", description.Text ?? "", barcode.Text ?? "",
                bin.Text ?? "", minimum, consumable.IsToggled, link.Text ?? "", selected.Order().ToArray());
            await ApplyAsync(page, save,
                () => inventory.ChangeAsync(HttpMethod.Put, $"parts/{part?.Id ?? 0}", change, InventoryJson.Default.PartChange));
            if (part is null && onCreated is not null && !page.Navigation.NavigationStack.Contains(page))
            {
                var added = inventory.Snapshot?.Parts.FirstOrDefault(item => string.Equals(item.Number, change.Number.Trim(), StringComparison.OrdinalIgnoreCase));
                if (added is not null) onCreated(added);
            }
        };
        await Navigation.PushAsync(page);
    }

    async Task ShowEquipmentAsync()
    {
        var find = new SearchBar { Placeholder = "Equipment name, make, or model" };
        var items = Stack(7);
        var create = PrimaryButton("Add equipment");
        var page = FormPage("Equipment", find, create, items);
        create.Clicked += async (_, _) => await ShowEquipmentEditorAsync(null);
        void Load()
        {
            create.IsEnabled = inventory.CanEdit;
            items.Children.Clear();
            var term = find.Text?.Trim() ?? "";
            foreach (var machine in (inventory.Snapshot?.Equipment ?? []).Where(item => $"{item.Name} {item.Make} {item.Model}".Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                var card = Card(Text(machine.DisplayName, 15, Ink, true));
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) => await ShowEquipmentEditorAsync(machine);
                card.GestureRecognizers.Add(tap);
                items.Children.Add(card);
            }
            if (items.Children.Count == 0) items.Children.Add(Text("No matching equipment.", 14, Muted));
        }
        page.Appearing += (_, _) => Load();
        find.TextChanged += (_, _) => Load();
        await Navigation.PushAsync(page);
    }

    async Task ShowEquipmentEditorAsync(EquipmentSnapshot? item)
    {
        var canWrite = inventory.CanEdit;
        var name = Input(item?.Name);
        var make = Input(item?.Make);
        var model = Input(item?.Model);
        name.IsReadOnly = make.IsReadOnly = model.IsReadOnly = !canWrite;
        var save = PrimaryButton("Save equipment");
        var archive = SecondaryButton("Remove equipment");
        var page = FormPage(item is null ? "Add equipment" : "Equipment details",
            Field("Name or unit ID (optional)", name), Field("Make", make), Field("Model", model),
            save, archive);
        save.IsVisible = canWrite;
        archive.IsVisible = canWrite && item is not null;
        save.Clicked += async (_, _) => await ApplyAsync(page, save, () => inventory.ChangeAsync(HttpMethod.Put,
            $"equipment/{item?.Id ?? 0}", new EquipmentChange(name.Text ?? "", make.Text ?? "", model.Text ?? ""), InventoryJson.Default.EquipmentChange));
        archive.Clicked += async (_, _) =>
        {
            if (item is not null) await ArchiveAsync(page, archive, $"equipment/{item.Id}", item.DisplayName);
        };
        await Navigation.PushAsync(page);
    }
}
