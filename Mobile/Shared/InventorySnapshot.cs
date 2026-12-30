namespace FarmInventory.Shared;

public sealed record PartSnapshot(
    int Id, string Number, string Description, string Barcode, string Bin,
    int ReorderLevel, bool IsConsumable, string SupplierUrl, long OnHand);

public sealed record EquipmentSnapshot(int Id, string Name, string Make, string Model)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"{Make} {Model}".Trim() : Name;
}

public sealed record PartFitment(int PartId, int EquipmentId);

public sealed record StockMovement(DateTime RecordedUtc, string PartNumber, string Description, int Quantity, string Equipment);

public sealed record InventorySnapshot(
    DateTimeOffset CapturedAtUtc,
    PartSnapshot[] Parts,
    EquipmentSnapshot[] Equipment,
    PartFitment[] Fitments,
    StockMovement[] History,
    bool CanEdit);

public sealed record PartChange(string Number, string Description, string Barcode, string Bin,
    int ReorderLevel, bool IsConsumable, string SupplierUrl, int[] EquipmentIds);

public sealed record EquipmentChange(string Name, string Make, string Model);
public sealed record StockLine(int PartId, int Quantity, int? EquipmentId);
public sealed record StockBatch(Guid RequestId, bool Issue, StockLine[] Lines);
