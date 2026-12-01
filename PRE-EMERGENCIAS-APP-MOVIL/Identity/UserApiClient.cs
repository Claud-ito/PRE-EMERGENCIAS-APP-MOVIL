using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PRE_EMERGENCIAS_APP_MOVIL.Services;
using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Identity;

public sealed class UserApiClient(
    HttpClient http, IApiEndpointSettings settings, MobileSession session)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>RF03 V5: filtros por estado y rol y búsqueda por correo.</summary>
    public async Task<IReadOnlyList<UserView>> ListAsync(
        UserStatusFilter status = UserStatusFilter.All, UserRole? role = null, string? email = null)
    {
        var query = "?status=" + status;
        if (role is not null) query += "&role=" + role;
        if (!string.IsNullOrWhiteSpace(email)) query += "&email=" + Uri.EscapeDataString(email.Trim());
        using var response = await SendAsync(HttpMethod.Get, UserRoutes.Base + query);
        return await response.Content.ReadFromJsonAsync<List<UserView>>(Json) ?? [];
    }

    public async Task<UserBulkDeletePreview> PreviewBulkDeleteAsync(UserListFilter filter)
    {
        using var response = await SendAsync(HttpMethod.Post, UserRoutes.Base + "/bulk-delete/preview", filter);
        return await response.Content.ReadFromJsonAsync<UserBulkDeletePreview>(Json)
            ?? throw new InvalidOperationException("La vista previa del borrado está vacía.");
    }

    public async Task<UserBulkDeleteResult> BulkDeleteAsync(UserBulkDeleteRequest request)
    {
        using var response = await SendAsync(HttpMethod.Post, UserRoutes.Base + "/bulk-delete", request);
        return await response.Content.ReadFromJsonAsync<UserBulkDeleteResult>(Json)
            ?? throw new InvalidOperationException("El resultado del borrado está vacío.");
    }

    /// <summary>Elimina una cuenta que su titular marcó Inactiva.</summary>
    public async Task DeleteAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Delete, UserRoutes.Base + "/" + id);
    }

    public async Task<IReadOnlyList<AuthorizedEmailView>> ListAuthorizedEmailsAsync(string? email = null)
    {
        var query = string.IsNullOrWhiteSpace(email) ? "" : "?email=" + Uri.EscapeDataString(email.Trim());
        using var response = await SendAsync(HttpMethod.Get, AuthorizedEmailRoutes.Base + query);
        return await response.Content.ReadFromJsonAsync<List<AuthorizedEmailView>>(Json) ?? [];
    }

    public async Task<AuthorizedEmailView> SaveAuthorizedEmailAsync(Guid? id, AuthorizedEmailInput input)
    {
        using var response = id is Guid existing
            ? await SendAsync(HttpMethod.Put, AuthorizedEmailRoutes.Base + "/" + existing, input)
            : await SendAsync(HttpMethod.Post, AuthorizedEmailRoutes.Base, input);
        return await response.Content.ReadFromJsonAsync<AuthorizedEmailView>(Json)
            ?? throw new InvalidOperationException("La respuesta está vacía.");
    }

    public async Task DeleteAuthorizedEmailAsync(Guid id)
    {
        using var response = await SendAsync(HttpMethod.Delete, AuthorizedEmailRoutes.Base + "/" + id);
    }

    /// <summary>RF03 V5: el titular marca su cuenta Activa o Inactiva; no bloquea el ingreso.</summary>
    public async Task<SessionUser> UpdateMyStatusAsync(bool isActive)
    {
        using var response = await SendAsync(HttpMethod.Put, AuthRoutes.MyStatus, new UpdateMyStatusRequest(isActive));
        var current = await response.Content.ReadFromJsonAsync<CurrentSessionResponse>(Json)
            ?? throw new InvalidOperationException("La respuesta está vacía.");
        return current.User;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string route, object? data = null)
    {
        if (!ApiEndpointSettings.TryNormalize(settings.CurrentUrl, out var address, out var error))
            throw new InvalidOperationException(error);
        using var request = new HttpRequestMessage(method, new Uri(new Uri(address + "/"), route));
        if (data is not null) request.Content = JsonContent.Create(data, options: Json);
        await session.AuthorizeAsync(request);
        var response = await http.SendAsync(request);
        if (response.IsSuccessStatusCode) return response;
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            session.ClearLocal();
            response.Dispose();
            throw new InvalidOperationException("La sesión venció o la cuenta fue eliminada.");
        }
        var message = "No se pudo completar la operación.";
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (body.RootElement.TryGetProperty("title", out var title))
                message = title.GetString() ?? message;
        }
        catch (JsonException) { }
        response.Dispose();
        throw new InvalidOperationException(message);
    }
}
