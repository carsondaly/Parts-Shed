using System.Text.Json;
using FarmInventory.Shared;
using SQLite;

namespace FarmInventory.Mobile;

internal sealed record StandaloneState(InventorySnapshot Inventory, int LastPartId, int LastEquipmentId,
    string[] ArchivedNumbers, string[] ArchivedBarcodes, string[] ArchivedEquipmentNames, Guid[] AppliedBatches)
{
    internal static StandaloneState Empty() => new(
        new InventorySnapshot(DateTimeOffset.UtcNow, [], [], [], [], true), 0, 0, [], [], [], []);
}

public sealed class StandaloneInventoryRow
{
    [PrimaryKey]
    public int Id { get; set; }
    public string Payload { get; set; } = "";
}

internal sealed class StandaloneInventory(string path)
{
    readonly SQLiteAsyncConnection database = InventoryCache.Open(path);
    static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    internal async Task<InventorySnapshot> ReadAsync()
    {
        await database.CreateTableAsync<StandaloneInventoryRow>();
        return Read(await database.FindAsync<StandaloneInventoryRow>(1)).Inventory;
    }

    internal async Task<InventorySnapshot> WriteAsync(Func<StandaloneState, StandaloneState> apply)
    {
        await database.CreateTableAsync<StandaloneInventoryRow>();
        InventorySnapshot? saved = null;
        await database.RunInTransactionAsync(connection =>
        {
            var current = Read(connection.Find<StandaloneInventoryRow>(1));
            var updated = apply(current);
            if (!ReferenceEquals(current, updated))
            {
                updated = updated with { Inventory = updated.Inventory with { CapturedAtUtc = DateTimeOffset.UtcNow } };
                connection.InsertOrReplace(new StandaloneInventoryRow
                {
                    Id = 1,
                    Payload = JsonSerializer.Serialize(updated, InventoryJson.Default.StandaloneState)
                });
            }
            saved = updated.Inventory;
        });
        return saved!;
    }

    static StandaloneState Read(StandaloneInventoryRow? row) => row is null ? StandaloneState.Empty()
        : JsonSerializer.Deserialize(row.Payload, InventoryJson.Default.StandaloneState)
          ?? throw new InvalidOperationException("Could not read the standalone inventory.");

    internal static StandaloneState SavePart(StandaloneState state, int id, PartChange change)
    {
        var inventory = state.Inventory;
        var previous = inventory.Parts.FirstOrDefault(part => part.Id == id);
        if (id != 0 && previous is null) throw new InventoryRejectedException("This part is no longer available.");
        var number = Field(change.Number, 100, "part number", true);
        var barcode = Field(change.Barcode, 100, "barcode");
        var url = Field(change.SupplierUrl, 2048, "part link");
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host)))
            throw new InventoryRejectedException("Enter an HTTP or HTTPS part link.");
        if (change.ReorderLevel < 0 || change.EquipmentIds is null ||
            change.EquipmentIds.Any(value => !inventory.Equipment.Any(machine => machine.Id == value)))
            throw new InventoryRejectedException("Check the reorder level and equipment selections.");
        var other = inventory.Parts.Where(part => part.Id != id);
        if (state.ArchivedNumbers.Contains(number, NameComparer) || other.Any(part => NameComparer.Equals(part.Number, number)))
            throw new InventoryRejectedException("That part number is already in use.");
        if (barcode.Length != 0 && (state.ArchivedBarcodes.Contains(barcode, NameComparer) ||
            other.Any(part => NameComparer.Equals(part.Barcode, barcode))))
            throw new InventoryRejectedException("That barcode is already in use.");

        var savedId = id == 0 ? checked(state.LastPartId + 1) : id;
        var part = new PartSnapshot(savedId, number, Field(change.Description, 250, "description", true),
            barcode, Field(change.Bin, 100, "bin"), change.ReorderLevel, change.IsConsumable, url, previous?.OnHand ?? 0);
        return state with { LastPartId = Math.Max(state.LastPartId, savedId), Inventory = inventory with
        {
            Parts = other.Append(part).OrderBy(item => item.Number, NameComparer).ToArray(),
            Fitments = inventory.Fitments.Where(item => item.PartId != savedId)
                .Concat(change.EquipmentIds.Distinct().Select(value => new PartFitment(savedId, value))).ToArray()
        }};
    }

    internal static StandaloneState SaveEquipment(StandaloneState state, int id, EquipmentChange change)
    {
        var inventory = state.Inventory;
        if (id != 0 && !inventory.Equipment.Any(item => item.Id == id))
            throw new InventoryRejectedException("This machine is no longer available.");
        var name = Field(change.Name, 100, "equipment name");
        var make = Field(change.Make, 100, "make");
        var model = Field(change.Model, 100, "model");
        if (name.Length + make.Length + model.Length == 0)
            throw new InventoryRejectedException("Enter an equipment name, make, or model.");
        var other = inventory.Equipment.Where(item => item.Id != id);
        if (name.Length != 0 && (state.ArchivedEquipmentNames.Contains(name, NameComparer) ||
            other.Any(item => NameComparer.Equals(item.Name, name))))
            throw new InventoryRejectedException("That equipment name is already in use.");
        var savedId = id == 0 ? checked(state.LastEquipmentId + 1) : id;
        return state with { LastEquipmentId = Math.Max(state.LastEquipmentId, savedId), Inventory = inventory with
        {
            Equipment = other.Append(new EquipmentSnapshot(savedId, name, make, model))
                .OrderBy(item => item.DisplayName, NameComparer).ToArray()
        }};
    }

    internal static StandaloneState Archive(StandaloneState state, bool equipment, int id)
    {
        var inventory = state.Inventory;
        if (equipment)
        {
            var machine = inventory.Equipment.FirstOrDefault(item => item.Id == id);
            if (machine is null) return state;
            return state with { ArchivedEquipmentNames = [.. state.ArchivedEquipmentNames, machine.Name], Inventory = inventory with
            {
                Equipment = inventory.Equipment.Where(item => item.Id != id).ToArray(),
                Fitments = inventory.Fitments.Where(item => item.EquipmentId != id).ToArray()
            }};
        }
        var part = inventory.Parts.FirstOrDefault(item => item.Id == id);
        if (part is null) return state;
        if (part.OnHand != 0) throw new InventoryRejectedException("A part can be archived once its on-hand quantity is zero.");
        return state with
        {
            ArchivedNumbers = [.. state.ArchivedNumbers, part.Number],
            ArchivedBarcodes = [.. state.ArchivedBarcodes, part.Barcode],
            Inventory = inventory with
            {
                Parts = inventory.Parts.Where(item => item.Id != id).ToArray(),
                Fitments = inventory.Fitments.Where(item => item.PartId != id).ToArray()
            }
        };
    }

    internal static StandaloneState MoveStock(StandaloneState state, StockBatch batch)
    {
        if (batch.RequestId == Guid.Empty || batch.Lines is null || batch.Lines.Length is < 1 or > 500 ||
            batch.Lines.Any(line => line.PartId <= 0 || line.Quantity <= 0 || line.EquipmentId is <= 0 ||
                (!batch.Issue && line.EquipmentId is not null)) ||
            batch.Lines.Select(line => line.PartId).Distinct().Count() != batch.Lines.Length)
            throw new InventoryRejectedException("Enter one positive quantity per part, with up to 500 lines per batch.");
        if (state.AppliedBatches.Contains(batch.RequestId)) return state;

        var inventory = state.Inventory;
        var parts = inventory.Parts.ToDictionary(part => part.Id);
        var movements = new List<StockMovement>();
        var now = DateTime.UtcNow;
        foreach (var line in batch.Lines)
        {
            if (!parts.TryGetValue(line.PartId, out var part))
                throw new InventoryRejectedException("A queued part is no longer available.");
            if (batch.Issue && part.OnHand < line.Quantity)
                throw new InventoryRejectedException($"Insufficient stock for {part.Number}. No lines were applied.");
            var destination = "";
            if (line.EquipmentId is int equipmentId)
            {
                var machine = inventory.Equipment.FirstOrDefault(item => item.Id == equipmentId);
                if (machine is null || !inventory.Fitments.Contains(new PartFitment(part.Id, equipmentId)))
                    throw new InventoryRejectedException($"The selected equipment no longer fits {part.Number}.");
                destination = machine.DisplayName;
            }
            var quantity = batch.Issue ? -line.Quantity : line.Quantity;
            parts[part.Id] = part with { OnHand = checked(part.OnHand + quantity) };
            movements.Add(new StockMovement(now, part.Number, part.Description, quantity, destination));
        }
        return state with { AppliedBatches = [.. state.AppliedBatches, batch.RequestId], Inventory = inventory with
        {
            Parts = inventory.Parts.Select(part => parts[part.Id]).ToArray(),
            History = [.. movements, .. inventory.History]
        }};
    }

    static string Field(string? value, int limit, string label, bool required = false)
    {
        value = value?.Trim() ?? "";
        if (value.Length > limit || (required && value.Length == 0))
            throw new InventoryRejectedException($"Check the {label} (up to {limit} characters).");
        return value;
    }
}
