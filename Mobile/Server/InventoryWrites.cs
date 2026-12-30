using Microsoft.Data.SqlClient;
using FarmInventory.Shared;

sealed class InventoryConflict(string message) : Exception(message);

sealed partial class SnapshotReader
{
    public Task<int> SavePartAsync(int id, PartChange part, CancellationToken token)
    {
        var number = Field(part.Number, 100, "part number", true);
        var description = Field(part.Description, 250, "description", true);
        var barcode = Field(part.Barcode, 100, "barcode");
        var bin = Field(part.Bin, 100, "bin");
        var url = Field(part.SupplierUrl, 2048, "part link");
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host)))
            throw new InventoryConflict("Enter an HTTP or HTTPS part link.");
        if (part.ReorderLevel < 0 || part.EquipmentIds is null || part.EquipmentIds.Any(value => value <= 0))
            throw new InventoryConflict("Check the reorder level and equipment selections.");

        return WriteAsync(async (connection, transaction) =>
        {
            var values = new object[] { number, description, barcode, bin, part.ReorderLevel, part.IsConsumable, url, id };
            var result = await Execute(connection, transaction, id == 0
                ? """
                  INSERT dbo.Part(Number, Description, Barcode, Bin, ReorderLevel, IsConsumable, SupplierUrl)
                  OUTPUT INSERTED.Id VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)
                  """
                : """
                  UPDATE dbo.Part SET Number=@p0, Description=@p1, Barcode=@p2, Bin=@p3,
                      ReorderLevel=@p4, IsConsumable=@p5, SupplierUrl=@p6
                  OUTPUT INSERTED.Id WHERE Id=@p7 AND IsArchived=0
                  """, token, values);
            if (result is not int savedId) throw new InventoryConflict("This part is no longer available.");

            await Execute(connection, transaction, "DELETE dbo.Fitment WHERE PartId=@p0", token, savedId);
            foreach (var equipmentId in part.EquipmentIds.Distinct().Order())
            {
                if (await Execute(connection, transaction, "SELECT Id FROM dbo.Equipment WITH (HOLDLOCK) WHERE Id=@p0 AND IsArchived=0",
                    token, equipmentId) is null)
                    throw new InventoryConflict("One of the selected machines is no longer available. Sync and try again.");
                await Execute(connection, transaction, "INSERT dbo.Fitment(PartId,EquipmentId) VALUES(@p0,@p1)", token, savedId, equipmentId);
            }
            return savedId;
        }, token);
    }

    public Task<int> SaveEquipmentAsync(int id, EquipmentChange item, CancellationToken token)
    {
        var name = Field(item.Name, 100, "equipment name");
        var make = Field(item.Make, 100, "make");
        var model = Field(item.Model, 100, "model");
        if (name.Length + make.Length + model.Length == 0)
            throw new InventoryConflict("Enter an equipment name, make, or model.");
        return WriteAsync(async (connection, transaction) =>
        {
            var result = await Execute(connection, transaction, id == 0
                ? "INSERT dbo.Equipment(Name,Make,Model) OUTPUT INSERTED.Id VALUES(@p0,@p1,@p2)"
                : "UPDATE dbo.Equipment SET Name=@p0,Make=@p1,Model=@p2 OUTPUT INSERTED.Id WHERE Id=@p3 AND IsArchived=0",
                token, name, make, model, id);
            return result is int savedId ? savedId : throw new InventoryConflict("This machine is no longer available.");
        }, token);
    }

    public Task ArchivePartAsync(int id, CancellationToken token) => WriteAsync(async (connection, transaction) =>
    {
        if (await LockPart(connection, transaction, id, token) is null) return false;
        if (await Quantity(connection, transaction, id, token) != 0)
            throw new InventoryConflict("A part can be archived once its on-hand quantity is zero.");
        await Execute(connection, transaction, "UPDATE dbo.Part SET IsArchived=1 WHERE Id=@p0", token, id);
        return true;
    }, token);

    public Task ArchiveEquipmentAsync(int id, CancellationToken token) => WriteAsync(async (connection, transaction) =>
    {
        await Execute(connection, transaction, "UPDATE dbo.Equipment SET IsArchived=1 WHERE Id=@p0", token, id);
        return true;
    }, token);

    public Task MoveStockAsync(StockBatch batch, CancellationToken token)
    {
        if (batch.RequestId == Guid.Empty || batch.Lines is null || batch.Lines.Length is < 1 or > 500 ||
            batch.Lines.Any(line => line is null || line.PartId <= 0 || line.Quantity <= 0 ||
                line.EquipmentId is <= 0 || (!batch.Issue && line.EquipmentId is not null)) ||
            batch.Lines.Select(line => line.PartId).Distinct().Count() != batch.Lines.Length)
            throw new InventoryConflict("Enter one positive quantity per part, with up to 500 lines per batch.");

        return WriteAsync(async (connection, transaction) =>
        {
            if (await Execute(connection, transaction, "SELECT RequestId FROM dbo.MobileStockBatch WITH (UPDLOCK,HOLDLOCK) WHERE RequestId=@p0",
                token, batch.RequestId) is not null) return false;
            foreach (var line in batch.Lines.OrderBy(line => line.PartId))
            {
                var number = await LockPart(connection, transaction, line.PartId, token);
                if (number is null) throw new InventoryConflict("A queued part is no longer available.");
                if (batch.Issue && line.Quantity > await Quantity(connection, transaction, line.PartId, token))
                    throw new InventoryConflict($"Insufficient stock for {number}. No lines were applied.");
                if (line.EquipmentId is int equipmentId && await Execute(connection, transaction, """
                    SELECT 1 FROM dbo.Fitment f WITH (HOLDLOCK) JOIN dbo.Equipment e WITH (HOLDLOCK)
                    ON e.Id=f.EquipmentId WHERE f.PartId=@p0 AND e.Id=@p1 AND e.IsArchived=0
                    """, token, line.PartId, equipmentId) is null)
                    throw new InventoryConflict($"The selected equipment no longer fits {number}.");
                await Execute(connection, transaction, "INSERT dbo.Movement(PartId, EquipmentId, Quantity) VALUES(@p0,@p1,@p2)",
                    token, line.PartId, (object?)line.EquipmentId ?? DBNull.Value, batch.Issue ? -line.Quantity : line.Quantity);
            }
            await Execute(connection, transaction, "INSERT dbo.MobileStockBatch(RequestId) VALUES(@p0)", token, batch.RequestId);
            return true;
        }, token);
    }

    async Task<T> WriteAsync<T>(Func<SqlConnection, SqlTransaction, Task<T>> action, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);
        var result = await action(connection, transaction);
        await transaction.CommitAsync(token);
        return result;
    }

    static Task<object?> LockPart(SqlConnection connection, SqlTransaction transaction, int id, CancellationToken token) =>
        Execute(connection, transaction, "SELECT Number FROM dbo.Part WITH (UPDLOCK,HOLDLOCK) WHERE Id=@p0 AND IsArchived=0", token, id);

    static async Task<long> Quantity(SqlConnection connection, SqlTransaction transaction, int id, CancellationToken token) =>
        (long)(await Execute(connection, transaction,
            "SELECT COALESCE(SUM(CONVERT(bigint,Quantity)),0) FROM dbo.Movement WHERE PartId=@p0", token, id))!;

    static async Task<object?> Execute(SqlConnection connection, SqlTransaction transaction, string sql, CancellationToken token, params object[] values)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        for (var index = 0; index < values.Length; index++) command.Parameters.AddWithValue($"@p{index}", values[index]);
        return await command.ExecuteScalarAsync(token);
    }

    static string Field(string? value, int limit, string name, bool required = false)
    {
        value = value?.Trim() ?? "";
        if ((required && value.Length == 0) || value.Length > limit)
            throw new InventoryConflict($"Check the {name} (up to {limit} characters).");
        return value;
    }
}
