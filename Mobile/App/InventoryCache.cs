using System.Text.Json;
using FarmInventory.Shared;
using SQLite;

namespace FarmInventory.Mobile;

internal sealed record CachedSnapshot(string Source, InventorySnapshot Snapshot);

internal sealed class InventoryCache(string path)
{
    static InventoryCache() => SQLitePCL.Batteries_V2.Init();
    readonly SQLiteAsyncConnection database = Open(path);

    internal static SQLiteAsyncConnection Open(string path) => new(path);

    internal async Task<CachedSnapshot?> ReadAsync()
    {
        await database.CreateTableAsync<InventoryCacheRow>();
        var stored = await database.FindAsync<InventoryCacheRow>(1);
        if (stored is null) return null;
        InventorySnapshot? snapshot;
        try { snapshot = JsonSerializer.Deserialize(stored.Payload, InventoryJson.Default.InventorySnapshot); }
        catch (JsonException) { snapshot = null; }
        if (snapshot is null)
        {
            await database.DeleteAsync<InventoryCacheRow>(1);
            return null;
        }
        return new CachedSnapshot(stored.Source, snapshot with { CanEdit = false });
    }

    internal async Task SaveAsync(string source, InventorySnapshot snapshot)
    {
        await database.CreateTableAsync<InventoryCacheRow>();
        await database.InsertOrReplaceAsync(new InventoryCacheRow
        {
            Id = 1,
            Source = source,
            Payload = JsonSerializer.Serialize(snapshot with { CanEdit = false }, InventoryJson.Default.InventorySnapshot)
        });
    }
}

public sealed class InventoryCacheRow
{
    [PrimaryKey]
    public int Id { get; set; }
    public string Source { get; set; } = "";
    public string Payload { get; set; } = "";
}
