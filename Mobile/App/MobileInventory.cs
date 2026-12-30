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
internal sealed record ServerSelection(PairedServer[] Servers, string? ActiveId)
{
    internal PairedServer? Active => Servers.FirstOrDefault(server => server.Id == ActiveId);
}
internal sealed record ServiceError(string Message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(InventorySnapshot))]
[JsonSerializable(typeof(ServerProfile))]
[JsonSerializable(typeof(ServerSelection))]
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
    ServerSelection? selection;
    int serverChanges;

    internal InventorySnapshot? Snapshot { get; private set; }
    internal string? ActiveServerName => selection?.Active?.Name;
    bool editorVerified;
    internal bool CanEdit => Volatile.Read(ref serverChanges) == 0 && editorVerified &&
        Connectivity.Current.NetworkAccess != NetworkAccess.None;

    internal async Task LoadCacheAsync()
    {
        await requests.WaitAsync();
        try { Snapshot = await ReadCacheAsync((await ReadSelectionAsync()).Active); }
        finally { requests.Release(); }
    }

    internal async Task<ServerSelection> ServersAsync()
    {
        await requests.WaitAsync();
        try { return await ReadSelectionAsync(); }
        finally { requests.Release(); }
    }

    internal async Task<ServerProfile?> ProfileAsync() => (await ServersAsync()).Active?.Profile;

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

    internal async Task SelectServerAsync(string id)
    {
        Interlocked.Increment(ref serverChanges);
        await requests.WaitAsync();
        try
        {
            var current = await ReadSelectionAsync();
            if (current.ActiveId == id) return;
            var selected = current.Servers.First(server => server.Id == id);
            var cached = await ReadCacheAsync(selected);
            await SaveSelectionAsync(current with { ActiveId = id });
            Snapshot = cached;
            editorVerified = false;
        }
        finally
        {
            Interlocked.Decrement(ref serverChanges);
            requests.Release();
        }
    }

    internal async Task PairAsync(PairingProfile pairing, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Enter a name for this server.");
        Interlocked.Increment(ref serverChanges);
        await requests.WaitAsync();
        try
        {
            var current = await ReadSelectionAsync();
            var existing = current.Servers.FirstOrDefault(server => server.Matches(pairing));
            var id = existing?.Id ?? Guid.NewGuid().ToString("N");
            if (current.Servers.Any(server => server.Id != id && string.Equals(server.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Another server already uses that name.");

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
            var server = (await ReadSelectionAsync()).Active ?? throw new InvalidOperationException("Pair a server in Settings first.");
            await DownloadAsync(server);
        }
        catch { editorVerified = false; throw; }
        finally { requests.Release(); }
    }

    internal async Task ChangeAsync<T>(HttpMethod method, string path, T value, JsonTypeInfo<T> json)
    {
        using var content = JsonContent.Create(value, json);
        await SendChangeAsync(method, path, content);
    }

    internal Task ArchiveAsync(string path) => SendChangeAsync(HttpMethod.Delete, path, null);

    internal async Task SendChangeAsync(HttpMethod method, string path, HttpContent? body)
    {
        var expectedSite = selection?.ActiveId;
        await requests.WaitAsync();
        try
        {
            if (!CanEdit) throw new InvalidOperationException("Sync with an editor key before making changes.");
            var server = (await ReadSelectionAsync()).Active ?? throw new InvalidOperationException("Pair a server in Settings first.");
            if (server.Id != expectedSite) throw new InvalidOperationException("The active server changed. Reopen the item on the active server.");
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
