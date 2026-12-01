using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PRE_EMERGENCIAS_APP_MOVIL.Services;
using PRE_EMERGENCIAS_APP_MOVIL.Identity;
using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

/// <summary>La sesión real agrega la credencial al mensaje, sin roles enviados por el formulario.</summary>
public interface IDianaMobileSession
{
    Task<AuthenticatedUser?> GetCurrentAsync();
    Task AuthorizeAsync(HttpRequestMessage request);
}
public sealed class PendingDianaMobileSession : IDianaMobileSession
{
    public Task<AuthenticatedUser?> GetCurrentAsync() => Task.FromResult<AuthenticatedUser?>(null);
    public Task AuthorizeAsync(HttpRequestMessage request) => throw new InvalidOperationException("Inicia sesión para continuar.");
}
public sealed class DianaApiClient(
    HttpClient http, IApiEndpointSettings settings,
    IDianaMobileSession session, MobileSession mobileSession)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() }
    };
    public async Task<T> GetAsync<T>(string route) {
        using var response = await SendCoreAsync(HttpMethod.Get, route, null);
        return await response.Content.ReadFromJsonAsync<T>(Json) ?? throw new InvalidOperationException("La respuesta está vacía.");
    }
    public async Task SendAsync(HttpMethod method, string route, object? data = null) {
        using var response = await SendCoreAsync(method, route, data);
    }
    /// <summary>
    /// Acepta rutas relativas ("incidents/...") y las de Contracts, que ya traen "api/v1/".
    /// Antes la ficha PDF pedía /api/v1/api/v1/... y recibía 404.
    /// </summary>
    internal static string Relative(string route)
    {
        var clean = route.TrimStart('/');
        var prefix = Univalle.Emergencias.Contracts.Common.ApiRoutes.ApiV1 + "/";
        return clean.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? clean[prefix.Length..] : clean;
    }

    private async Task<HttpResponseMessage> SendCoreAsync(HttpMethod method, string route, object? data) {
        var user = await session.GetCurrentAsync();
        if (user is null || !user.IsActive) throw new InvalidOperationException("Inicia sesión con una cuenta activa.");
        if (!ApiEndpointSettings.TryNormalize(settings.CurrentUrl, out var address, out var error)) throw new InvalidOperationException(error);
        using var request = new HttpRequestMessage(method, address + "/api/v1/" + Relative(route));
        if (data is not null) request.Content = JsonContent.Create(data, options: Json);
        await session.AuthorizeAsync(request);
        var response = await http.SendAsync(request);
        if (response.IsSuccessStatusCode) return response;
        if (response.StatusCode == HttpStatusCode.Unauthorized) mobileSession.ClearLocal();
        string message = "No se pudo completar la operación.";
        try {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (body.RootElement.TryGetProperty("title", out var title)) message = title.GetString() ?? message;
        } catch (JsonException) { }
        response.Dispose();
        throw new InvalidOperationException(message);
    }
}
