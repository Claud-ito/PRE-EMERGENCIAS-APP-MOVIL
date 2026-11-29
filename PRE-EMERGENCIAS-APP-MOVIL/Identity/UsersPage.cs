using System.Net.Http;
using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Identity;

/// <summary>
/// RF03 V5 (adaptación mínima; el diseño final de la pantalla corresponde a Diana): SySO/Mantenimiento
/// filtran por estado y rol, buscan por correo y eliminan solo cuentas marcadas Inactivas.
/// Las cuentas las crea cada persona con su registro.
/// </summary>
public sealed class UsersPage : ContentPage
{
    private static readonly (string Label, UserRole? Role)[] Roles =
    [
        ("Todos los roles", null), ("Comunidad/Testigo", UserRole.ComunidadTestigo), ("SySO", UserRole.SySO),
        ("Mantenimiento", UserRole.Mantenimiento), ("Líder de brigada", UserRole.LiderBrigada),
        ("Brigadista", UserRole.Brigadista), ("Médico", UserRole.Medico)
    ];

    private readonly UserApiClient _api;
    private readonly Picker _status = new() { Title = "Estado" };
    private readonly Picker _role = new() { Title = "Rol" };
    private readonly SearchBar _email = new() { Placeholder = "Buscar por correo" };
    private readonly Label _message = new();
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };

    public UsersPage(UserApiClient api)
    {
        _api = api;
        Title = "Usuarios";
        foreach (var name in new[] { "Todas", "Activas", "Inactivas" }) _status.Items.Add(name);
        foreach (var role in Roles) _role.Items.Add(role.Label);
        _status.SelectedIndex = 0;
        _role.SelectedIndex = 0;
        _status.SelectedIndexChanged += async (_, _) => await RefreshAsync();
        _role.SelectedIndexChanged += async (_, _) => await RefreshAsync();
        _email.SearchButtonPressed += async (_, _) => await RefreshAsync();
        var refresh = new Button { Text = "Actualizar lista" };
        refresh.Clicked += async (_, _) => await RefreshAsync();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 28),
                Spacing = 12,
                Children =
                {
                    new Label { Text = "Gestión de cuentas", FontSize = 24, FontAttributes = FontAttributes.Bold },
                    new Label { Text = "Solo se eliminan cuentas que su titular marcó como Inactivas." },
                    _status, _role, _email, refresh, _message, _list
                }
            }
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var users = await _api.ListAsync(
                (UserStatusFilter)Math.Max(0, _status.SelectedIndex),
                Roles[Math.Max(0, _role.SelectedIndex)].Role,
                _email.Text);
            _list.Clear();
            foreach (var user in users)
            {
                var row = new VerticalStackLayout { Spacing = 4 };
                row.Add(new Label
                {
                    Text = $"{user.Username} · {user.Email}\n{user.Role} · {(user.IsActive ? "Activa" : "Inactiva")}"
                });
                if (!user.IsActive)
                {
                    var delete = new Button { Text = "Eliminar cuenta" };
                    delete.Clicked += async (_, _) => await DeleteAsync(user);
                    row.Add(delete);
                }
                _list.Add(new Border { Padding = 10, Content = row });
            }
            if (users.Count == 0) _list.Add(new Label { Text = "No hay cuentas para mostrar." });
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            _message.Text = ex is HttpRequestException ? "No se pudo conectar con la API." : ex.Message;
        }
    }

    private async Task DeleteAsync(UserView user)
    {
        var confirmed = await DisplayAlertAsync("Eliminar cuenta",
            $"Se eliminará {user.Username}, se cerrarán sus sesiones y perderá sus autorizaciones. ¿Continuar?",
            "Eliminar", "Cancelar");
        if (!confirmed) return;
        try
        {
            await _api.DeleteAsync(user.UserId);
            _message.Text = "Cuenta eliminada.";
            await RefreshAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            _message.Text = ex is HttpRequestException ? "No se pudo conectar con la API." : ex.Message;
        }
    }
}
