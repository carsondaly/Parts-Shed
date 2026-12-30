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
internal sealed record ServiceError(string Message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(InventorySnapshot))]
[JsonSerializable(typeof(ServerProfile))]
[JsonSerializable(typeof(ServiceError))]
[JsonSerializable(typeof(EquipmentChange))]
[JsonSerializable(typeof(PartChange))]
[JsonSerializable(typeof(StockBatch))]
internal partial class InventoryJson : JsonSerializerContext;

public sealed class MobileInventory
{
    const string ProfileKey = "farm-inventory-server";
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    readonly InventoryCache cache = new(Path.Combine(FileSystem.AppDataDirectory, "inventory-cache.db3"));
    readonly SemaphoreSlim requests = new(1, 1);

    internal InventorySnapshot? Snapshot { get; private set; }
    internal string? CachedSource { get; private set; }
    bool editorVerified;
    internal bool CanEdit => editorVerified && Connectivity.Current.NetworkAccess != NetworkAccess.None;

    internal async Task LoadCacheAsync()
    {
        var stored = await cache.ReadAsync();
        if (stored is null) return;
        Snapshot = stored.Snapshot;
        CachedSource = stored.Source;
    }

    internal async Task<ServerProfile?> ProfileAsync()
    {
        string? value;
        try { value = await SecureStorage.Default.GetAsync(ProfileKey); }
        catch (Exception) { return null; }
        if (value is null) return null;
        try { return JsonSerializer.Deserialize(value, InventoryJson.Default.ServerProfile); }
        catch (JsonException) { return null; }
    }

    internal async Task PairAsync(PairingProfile pairing)
    {
        var profile = new ServerProfile(pairing.Address, pairing.EditKey ?? pairing.AccessKey, pairing.CertificateSha256);
        await requests.WaitAsync();
        try { await DownloadAsync(profile, saveProfile: true); }
        finally { requests.Release(); }
    }

    internal async Task SyncAsync()
    {
        await requests.WaitAsync();
        try
        {
            var profile = await ProfileAsync() ?? throw new InvalidOperationException("Set the server address and access key first.");
            await DownloadAsync(profile);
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
        await requests.WaitAsync();
        try
        {
            if (!CanEdit) throw new InvalidOperationException("Sync with an editor key before making changes.");
            var profile = await ProfileAsync() ?? throw new InvalidOperationException("Set up the server connection first.");
            using (var response = await SendAsync(profile, method, path, body))
                await EnsureSuccessAsync(response);
            try { await DownloadAsync(profile); }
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

    async Task DownloadAsync(ServerProfile profile, bool saveProfile = false)
    {
        using var response = await SendAsync(profile, HttpMethod.Get, "snapshot", null);
        await EnsureSuccessAsync(response);
        var downloaded = await response.Content.ReadFromJsonAsync(InventoryJson.Default.InventorySnapshot)
            ?? throw new InvalidOperationException("The server returned an empty inventory response.");
        if (downloaded.Parts is null || downloaded.Equipment is null || downloaded.Fitments is null || downloaded.History is null)
            throw new InvalidOperationException("The server returned an incomplete inventory response.");
        if (saveProfile)
            await SecureStorage.Default.SetAsync(ProfileKey,
                JsonSerializer.Serialize(profile, InventoryJson.Default.ServerProfile));
        await cache.SaveAsync(profile.Address, downloaded);
        Snapshot = downloaded;
        CachedSource = profile.Address;
        editorVerified = downloaded.CanEdit;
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
