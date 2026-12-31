using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FarmInventory.Shared;

namespace FarmInventory.Mobile;

internal sealed record ServerProfile(string Address, string AccessKey, string? CertificateSha256 = null);
internal sealed record PairedServer(string Id, string Name, ServerProfile Profile)
{
    internal bool Matches(PairingProfile pairing) => Profile.CertificateSha256 is null
        ? pairing.CertificateSha256 is null && string.Equals(Profile.Address, pairing.Address, StringComparison.OrdinalIgnoreCase)
        : string.Equals(Profile.CertificateSha256, pairing.CertificateSha256, StringComparison.OrdinalIgnoreCase);
}
internal sealed record ServerSelection(PairedServer[] Servers, string? ActiveId, bool Standalone = false)
{
    internal PairedServer? Active => Servers.FirstOrDefault(server => server.Id == ActiveId);
}
internal sealed record ServiceError(string Message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(InventorySnapshot))]
[JsonSerializable(typeof(ServerProfile))]
[JsonSerializable(typeof(ServerSelection))]
[JsonSerializable(typeof(StandaloneState))]
[JsonSerializable(typeof(ServiceError))]
[JsonSerializable(typeof(EquipmentChange))]
[JsonSerializable(typeof(PartChange))]
[JsonSerializable(typeof(StockBatch))]
internal partial class InventoryJson : JsonSerializerContext;

public sealed class MobileInventory
{
    const string LegacyProfileKey = "farm-inventory-server";
    const string SelectionKey = "parts-shed-servers";
    const string LegacyServerId = "legacy";
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    readonly SemaphoreSlim requests = new(1, 1);
    readonly StandaloneInventory standalone = new(Path.Combine(FileSystem.AppDataDirectory, "standalone-inventory.db3"));
    ServerSelection? selection;
    int serverChanges;

    internal InventorySnapshot? Snapshot { get; private set; }
    internal string? ActiveServerName => selection?.Active?.Name;
    internal bool IsStandalone => selection?.Standalone == true;
    bool editorVerified;
    internal bool CanEdit => Volatile.Read(ref serverChanges) == 0 &&
        (IsStandalone ? Snapshot is not null : editorVerified && Connectivity.Current.NetworkAccess != NetworkAccess.None);

    internal async Task LoadCacheAsync()
    {
        await requests.WaitAsync();
        try { Snapshot = await ReadWorkspaceAsync(await ReadSelectionAsync()); }
        finally { requests.Release(); }
    }

    internal async Task<ServerSelection> ServersAsync()
    {
        await requests.WaitAsync();
        try { return await ReadSelectionAsync(); }
        finally { requests.Release(); }
    }

    internal async Task<ServerProfile?> ProfileAsync()
    {
        var current = await ServersAsync();
        return current.Standalone ? null : current.Active?.Profile;
    }

    async Task<ServerSelection> ReadSelectionAsync()
    {
        if (selection is not null) return selection;
        var saved = await SecureStorage.Default.GetAsync(SelectionKey);
        if (saved is not null)
            return selection = JsonSerializer.Deserialize(saved, InventoryJson.Default.ServerSelection)
                ?? throw new InvalidOperationException("Could not read saved servers.");

        var legacy = await SecureStorage.Default.GetAsync(LegacyProfileKey);
        var profile = legacy is null ? null : JsonSerializer.Deserialize(legacy, InventoryJson.Default.ServerProfile);
        if (profile is null) return selection = new ServerSelection([], null);

        var migrated = new ServerSelection([new(LegacyServerId, new Uri(profile.Address).Host, profile)], LegacyServerId);
        await SaveSelectionAsync(migrated);
        SecureStorage.Default.Remove(LegacyProfileKey);
        return migrated;
    }

    async Task SaveSelectionAsync(ServerSelection updated)
    {
        await SecureStorage.Default.SetAsync(SelectionKey, JsonSerializer.Serialize(updated, InventoryJson.Default.ServerSelection));
        selection = updated;
    }

    static InventoryCache CacheFor(string id) => new(Path.Combine(FileSystem.AppDataDirectory,
        id == LegacyServerId ? "inventory-cache.db3" : $"inventory-cache-{id}.db3"));

    static async Task<InventorySnapshot?> ReadCacheAsync(PairedServer? server)
    {
        if (server is null) return null;
        var stored = await CacheFor(server.Id).ReadAsync();
        return stored?.Source == server.Profile.Address ? stored.Snapshot : null;
    }

    Task<InventorySnapshot?> ReadWorkspaceAsync(ServerSelection current) => current.Standalone
        ? ReadStandaloneAsync() : ReadCacheAsync(current.Active);

    async Task<InventorySnapshot?> ReadStandaloneAsync() => await standalone.ReadAsync();

    internal Task SelectServerAsync(string id) => ChangeWorkspaceAsync(current =>
        current.Servers.Any(server => server.Id == id)
            ? current with { ActiveId = id, Standalone = false }
            : throw new InvalidOperationException("This server is no longer available."));

    internal Task SetStandaloneAsync(bool enabled) =>
        ChangeWorkspaceAsync(current => current with { Standalone = enabled });

    async Task ChangeWorkspaceAsync(Func<ServerSelection, ServerSelection> change)
    {
        Interlocked.Increment(ref serverChanges);
        await requests.WaitAsync();
        try
        {
            var current = await ReadSelectionAsync();
            var updated = change(current);
            if (current == updated) return;
            var cached = await ReadWorkspaceAsync(updated);
            await SaveSelectionAsync(updated);
            Snapshot = cached;
            editorVerified = false;
        }
        finally
        {
            Interlocked.Decrement(ref serverChanges);
            requests.Release();
        }
    }

    internal async Task RenameServerAsync(string id, string name)
    {
        name = name.Trim();
        await requests.WaitAsync();
        try
        {
            var current = await ReadSelectionAsync();
            ValidateName(current, id, name);
            await SaveSelectionAsync(current with
            {
                Servers = current.Servers.Select(server => server.Id == id ? server with { Name = name } : server).ToArray()
            });
        }
        finally { requests.Release(); }
    }

    static void ValidateName(ServerSelection current, string id, string name)
    {
        if (name.Length is < 1 or > 60) throw new InvalidOperationException("Enter a server nickname of up to 60 characters.");
        if (current.Servers.Any(server => server.Id != id && string.Equals(server.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Another server already uses that nickname.");
    }

    internal async Task PairAsync(PairingProfile pairing, string name)
    {
        name = name.Trim();
        Interlocked.Increment(ref serverChanges);
        await requests.WaitAsync();
        try
        {
            var current = await ReadSelectionAsync();
            var existing = current.Servers.FirstOrDefault(server => server.Matches(pairing));
            var id = existing?.Id ?? Guid.NewGuid().ToString("N");
            ValidateName(current, id, name);

            var profile = new ServerProfile(pairing.Address, pairing.EditKey ?? pairing.AccessKey, pairing.CertificateSha256);
            var paired = new PairedServer(id, name, profile);
            var downloaded = await FetchSnapshotAsync(profile);
            await CacheFor(id).SaveAsync(profile.Address, downloaded);
            PairedServer[] servers = existing is null
                ? [.. current.Servers, paired]
                : current.Servers.Select(server => server.Id == id ? paired : server).ToArray();
            await SaveSelectionAsync(new ServerSelection(servers, id));
            SetSnapshot(downloaded);
        }
        finally
        {
            Interlocked.Decrement(ref serverChanges);
            requests.Release();
        }
    }

    internal async Task SyncAsync()
    {
        await requests.WaitAsync();
        try
        {
            var current = await ReadSelectionAsync();
            if (current.Standalone)
            {
                SetSnapshot(await standalone.ReadAsync());
                return;
            }
            var server = current.Active ?? throw new InvalidOperationException("Pair a server in Settings first.");
            await DownloadAsync(server);
        }
        catch { editorVerified = false; throw; }
        finally { requests.Release(); }
    }

    internal Task SavePartAsync(int id, PartChange value) =>
        ChangeAsync(HttpMethod.Put, $"parts/{id}", value, InventoryJson.Default.PartChange,
            local => StandaloneInventory.SavePart(local, id, value));

    internal Task SaveEquipmentAsync(int id, EquipmentChange value) =>
        ChangeAsync(HttpMethod.Put, $"equipment/{id}", value, InventoryJson.Default.EquipmentChange,
            local => StandaloneInventory.SaveEquipment(local, id, value));

    internal Task MoveStockAsync(StockBatch value) =>
        ChangeAsync(HttpMethod.Post, "stock", value, InventoryJson.Default.StockBatch,
            local => StandaloneInventory.MoveStock(local, value));

    internal Task ArchiveAsync(bool equipment, int id) =>
        SendChangeAsync(HttpMethod.Delete, $"{(equipment ? "equipment" : "parts")}/{id}", null,
            local => StandaloneInventory.Archive(local, equipment, id));

    async Task ChangeAsync<T>(HttpMethod method, string path, T value, JsonTypeInfo<T> json,
        Func<StandaloneState, StandaloneState> localChange)
    {
        using var content = JsonContent.Create(value, json);
        await SendChangeAsync(method, path, content, localChange);
    }

    async Task SendChangeAsync(HttpMethod method, string path, HttpContent? body, Func<StandaloneState, StandaloneState> localChange)
    {
        var expected = selection;
        await requests.WaitAsync();
        try
        {
            var current = await ReadSelectionAsync();
            if (expected?.ActiveId != current.ActiveId || expected?.Standalone != current.Standalone)
                throw new InvalidOperationException("The active inventory changed. Reopen the item before making changes.");
            if (!CanEdit) throw new InvalidOperationException("This inventory is currently read-only.");
            if (current.Standalone)
            {
                SetSnapshot(await standalone.WriteAsync(localChange));
                return;
            }
            var server = current.Active ?? throw new InvalidOperationException("Pair a server in Settings first.");
            using (var response = await SendAsync(server.Profile, method, path, body))
                await EnsureSuccessAsync(response);
            try { await DownloadAsync(server); }
            catch (Exception error)
            {
                editorVerified = false;
                throw new SavedChangeException("The server saved your change. Sync the inventory again to refresh this phone.", error);
            }
        }
        catch (HttpRequestException) { editorVerified = false; throw; }
        catch (TaskCanceledException) { editorVerified = false; throw; }
        finally { requests.Release(); }
    }

    async Task DownloadAsync(PairedServer server)
    {
        var downloaded = await FetchSnapshotAsync(server.Profile);
        await CacheFor(server.Id).SaveAsync(server.Profile.Address, downloaded);
        SetSnapshot(downloaded);
    }

    void SetSnapshot(InventorySnapshot snapshot)
    {
        Snapshot = snapshot;
        editorVerified = snapshot.CanEdit;
    }

    async Task<InventorySnapshot> FetchSnapshotAsync(ServerProfile profile)
    {
        using var response = await SendAsync(profile, HttpMethod.Get, "snapshot", null);
        await EnsureSuccessAsync(response);
        var downloaded = await response.Content.ReadFromJsonAsync(InventoryJson.Default.InventorySnapshot)
            ?? throw new InvalidOperationException("The server returned an empty inventory response.");
        if (downloaded.Parts is null || downloaded.Equipment is null || downloaded.Fitments is null || downloaded.History is null)
            throw new InvalidOperationException("The server returned an incomplete inventory response.");
        return downloaded;
    }

    async Task<HttpResponseMessage> SendAsync(ServerProfile profile, HttpMethod method, string path, HttpContent? body)
    {
        var origin = ValidateAddress(profile.Address);
        using var request = new HttpRequestMessage(method, new Uri(origin, "/api/v1/inventory/" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profile.AccessKey);
        request.Content = body;
        if (profile.CertificateSha256 is null) return await http.SendAsync(request);

        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null && DateTime.Now >= certificate.NotBefore && DateTime.Now <= certificate.NotAfter &&
                string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256), profile.CertificateSha256,
                    StringComparison.OrdinalIgnoreCase)
        };
        using var pinned = new HttpClient(handler) { Timeout = http.Timeout };
        return await pinned.SendAsync(request);
    }

    static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("The server did not accept the access key. Check Settings.");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException("The server denied access. Check HTTPS and your access key permissions.");
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var error = await response.Content.ReadFromJsonAsync(InventoryJson.Default.ServiceError);
            throw new InventoryRejectedException(error?.Message ?? "The server could not apply this change.");
        }
        throw new InvalidOperationException($"The inventory server returned HTTP {(int)response.StatusCode}.");
    }

    static Uri ValidateAddress(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host) ||
            uri.AbsolutePath != "/" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Enter the HTTPS server address and port, without a page path.");
#if DEBUG && ANDROID
        if (uri.Scheme == "http" && uri.Host == "10.0.2.2") return uri;
#endif
        if (uri.Scheme != "https") throw new InvalidOperationException("Use an HTTPS server address.");
        return uri;
    }
}

sealed class SavedChangeException(string message, Exception inner) : Exception(message, inner);
sealed class InventoryRejectedException(string message) : Exception(message);
