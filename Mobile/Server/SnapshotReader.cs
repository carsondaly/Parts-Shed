using System.Data;
using FarmInventory.Shared;
using Microsoft.Data.SqlClient;

sealed partial class SnapshotReader(string connectionString)
{
    public async Task<InventorySnapshot> ReadAsync(bool canEdit, CancellationToken cancellationToken)
    {
        var parts = new List<PartSnapshot>();
        var equipment = new List<EquipmentSnapshot>();
        var fitments = new List<PartFitment>();
        var history = new List<StockMovement>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await using var command = new SqlCommand("""
            SELECT p.Id, p.Number, p.Description, p.Barcode, p.Bin, p.ReorderLevel, p.IsConsumable,
                   p.SupplierUrl, COALESCE(s.OnHand, 0)
            FROM dbo.Part p
            OUTER APPLY (SELECT SUM(CONVERT(bigint, Quantity)) AS OnHand FROM dbo.Movement WHERE PartId = p.Id) s
            WHERE p.IsArchived = 0 ORDER BY p.Number;
            SELECT Id, Name, Make, Model FROM dbo.Equipment WHERE IsArchived = 0 ORDER BY Id;
            SELECT f.PartId, f.EquipmentId FROM dbo.Fitment f
            JOIN dbo.Part p ON p.Id = f.PartId JOIN dbo.Equipment e ON e.Id = f.EquipmentId
            WHERE p.IsArchived = 0 AND e.IsArchived = 0 ORDER BY f.PartId, f.EquipmentId;
            SELECT m.RecordedUtc, p.Number, p.Description, m.Quantity,
                   COALESCE(NULLIF(e.Name, ''), LTRIM(RTRIM(CONCAT(e.Make, ' ', e.Model))))
            FROM dbo.Movement m JOIN dbo.Part p ON p.Id = m.PartId
            LEFT JOIN dbo.Equipment e ON e.Id = m.EquipmentId ORDER BY m.Id DESC;
            """, connection, transaction);

        await using (var rows = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await rows.ReadAsync(cancellationToken))
                parts.Add(new PartSnapshot(rows.GetInt32(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                    rows.GetString(4), rows.GetInt32(5), rows.GetBoolean(6), rows.GetString(7), rows.GetInt64(8)));
            await rows.NextResultAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
                equipment.Add(new EquipmentSnapshot(rows.GetInt32(0), rows.GetString(1), rows.GetString(2), rows.GetString(3)));
            await rows.NextResultAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
                fitments.Add(new PartFitment(rows.GetInt32(0), rows.GetInt32(1)));
            await rows.NextResultAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
                history.Add(new StockMovement(DateTime.SpecifyKind(rows.GetDateTime(0), DateTimeKind.Utc),
                    rows.GetString(1), rows.GetString(2), rows.GetInt32(3), rows.GetString(4)));
        }

        var capturedAt = DateTimeOffset.UtcNow;
        await transaction.CommitAsync(cancellationToken);
        return new InventorySnapshot(capturedAt, parts.ToArray(), equipment.ToArray(), fitments.ToArray(), history.ToArray(), canEdit);
    }
}
