using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using FarmInventory.Shared;
using Microsoft.Data.SqlClient;

bool managed = args.Length == 1 && args[0] == "--managed";
if (managed && !OperatingSystem.IsWindows()) return;
var builder = WebApplication.CreateBuilder(managed ? Array.Empty<string>() : args);
using var host = managed && OperatingSystem.IsWindows() ? ManagedHost.Start(builder) : null;
if (managed && host is null) return;
var accessKey = builder.Configuration["Inventory:AccessKey"];
if (string.IsNullOrWhiteSpace(accessKey) || accessKey.Length < 32 || accessKey.Any(char.IsWhiteSpace))
    throw new InvalidOperationException("Set Inventory__AccessKey to a random key of at least 32 characters without spaces.");

var server = builder.Configuration["Inventory:SqlServer"] ?? @"lpc:.\SQLEXPRESS";
bool localSql = server.StartsWith("lpc:", StringComparison.OrdinalIgnoreCase);
var connection = new SqlConnectionStringBuilder
{
    DataSource = server,
    InitialCatalog = "FarmInventory",
    IntegratedSecurity = true,
    ConnectTimeout = 5,
    Encrypt = localSql ? SqlConnectionEncryptOption.Optional : SqlConnectionEncryptOption.Mandatory,
    TrustServerCertificate = localSql
};
builder.Services.AddSingleton(new SnapshotReader(connection.ConnectionString));
var expectedKey = Hash(accessKey);
var editKey = builder.Configuration["Inventory:EditKey"];
if (editKey is not null && (editKey.Length < 32 || editKey.Any(char.IsWhiteSpace) || editKey == accessKey))
    throw new InvalidOperationException("Use a different random Inventory__EditKey of at least 32 characters.");
var editorKey = editKey is null ? null : Hash(editKey);
var allowLocalHttp = builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Inventory:AllowLoopbackHttp");
var app = builder.Build();
if (host is not null && OperatingSystem.IsWindows())
{
    app.Lifetime.ApplicationStarted.Register(() => LocalPairing.Publish(host.Pairing, host.Pairing.EditKey));
}
else if (builder.Configuration["Inventory:PairingAddress"] is string pairingAddress)
{
    var pairing = new PairingProfile(pairingAddress, accessKey);
    if (editKey is not null) _ = new PairingProfile(pairing.Address, editKey);
    if (pairing.Address.StartsWith("http:", StringComparison.Ordinal) && !allowLocalHttp)
        throw new InvalidOperationException("Use an HTTPS address for phone pairing.");
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        if (!OperatingSystem.IsWindows()) return;
        try { LocalPairing.Publish(pairing, editKey); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            app.Logger.LogWarning("Could not share pairing details with the desktop application. Enter the address and access key manually.");
        }
    });
}
app.UseExceptionHandler(handler => handler.Run(context =>
    Results.Problem("The inventory server could not complete the request. Check the server log.").ExecuteAsync(context)));

var routes = app.MapGroup("/api/v1/inventory");
routes.AddEndpointFilter(async (invocation, next) =>
{
    var context = invocation.HttpContext;
    context.Response.Headers.CacheControl = "no-store";
    var peer = context.Connection.RemoteIpAddress;
    if (!context.Request.IsHttps && !(allowLocalHttp && peer is not null && IPAddress.IsLoopback(peer)))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization.ToString(), out var auth) ||
        !string.Equals(auth.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
        auth.Parameter is null)
        return Unauthorized(context);
    byte[] supplied = Hash(auth.Parameter);
    bool canEdit = editorKey is not null && CryptographicOperations.FixedTimeEquals(editorKey, supplied);
    if (!canEdit && !CryptographicOperations.FixedTimeEquals(expectedKey, supplied))
        return Unauthorized(context);
    context.Items["CanEdit"] = canEdit;
    if (context.Request.Method != HttpMethods.Get && !canEdit)
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    try { return await next(invocation); }
    catch (InventoryConflict error) { return Results.Conflict(new { message = error.Message }); }
    catch (SqlException error) when (error.Number is 2601 or 2627)
    {
        return Results.Conflict(new { message = "A catalog record already uses that part number, barcode, or equipment name." });
    }
});

routes.MapGet("/snapshot", async (HttpContext context, SnapshotReader reader, CancellationToken token) =>
    Results.Ok(await reader.ReadAsync((bool)context.Items["CanEdit"]!, token)));
routes.MapPut("/parts/{id:int:min(0)}", async (int id, PartChange part, SnapshotReader reader, CancellationToken token) =>
    Results.Ok(await reader.SavePartAsync(id, part, token)));
routes.MapPut("/equipment/{id:int:min(0)}", async (int id, EquipmentChange item, SnapshotReader reader, CancellationToken token) =>
    Results.Ok(await reader.SaveEquipmentAsync(id, item, token)));
routes.MapDelete("/parts/{id:int:min(1)}", async (int id, SnapshotReader reader, CancellationToken token) =>
{
    await reader.ArchivePartAsync(id, token);
    return Results.NoContent();
});
routes.MapDelete("/equipment/{id:int:min(1)}", async (int id, SnapshotReader reader, CancellationToken token) =>
{
    await reader.ArchiveEquipmentAsync(id, token);
    return Results.NoContent();
});
routes.MapPost("/stock", async (StockBatch batch, SnapshotReader reader, CancellationToken token) =>
{
    await reader.MoveStockAsync(batch, token);
    return Results.NoContent();
});
app.Run();

static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
static IResult Unauthorized(HttpContext context)
{
    context.Response.Headers.WWWAuthenticate = "Bearer";
    return Results.Unauthorized();
}
