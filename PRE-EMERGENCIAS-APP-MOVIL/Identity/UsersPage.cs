using System.Net.Http;
using PRE_EMERGENCIAS_APP_MOVIL.Diana;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Locations;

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
    private readonly Button _deleteAll = new() { Text = "Eliminar Todos" };
    private readonly Label _message = new();
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };
    private readonly Entry _authorizedEmail = new() { Placeholder = "Correo institucional autorizado", Keyboard = Keyboard.Email };
    private readonly VerticalStackLayout _authorizedRows = new() { Spacing = 6 };
    private readonly VerticalStackLayout _authorizedList = new() { Spacing = 6 };
    private readonly DianaApiClient _diana;
    private readonly Dictionary<UserRole, CheckBox> _authorizedRoles = [];
    private List<BrigadeView> _allBrigades = [];
    private readonly Picker _module = new() { Title = "Vínculo con módulo" };
    private readonly Picker _brigade = new() { Title = "Vínculo con brigada" };
    private IReadOnlyList<AuthorizedEmailView> _authorized = [];
    private Guid? _editingAuthorizedId;
    private static readonly UserRole[] AdminRoles = [UserRole.SySO, UserRole.Mantenimiento, UserRole.LiderBrigada, UserRole.Brigadista, UserRole.Medico];

    public UsersPage(UserApiClient api, Diana.DianaApiClient diana)
    {
        _api = api;
        _diana = diana;
        Title = "Usuarios";
        foreach (var name in new[] { "Todas", "Activas", "Inactivas" }) _status.Items.Add(name);
        foreach (var role in Roles) _role.Items.Add(role.Label);
        _status.SelectedIndex = 0;
        _role.SelectedIndex = 0;
        _status.SelectedIndexChanged += async (_, _) => await RefreshAsync();
        _role.SelectedIndexChanged += async (_, _) => await RefreshAsync();
        _email.SearchButtonPressed += async (_, _) => await RefreshAsync();
        foreach (var role in AdminRoles) { var check = new CheckBox(); _authorizedRoles[role] = check;
            _authorizedRows.Add(new HorizontalStackLayout { Spacing = 8, Children = { check, new Label { Text = role.ToString(), VerticalOptions = LayoutOptions.Center } } }); }
        _module.SelectedIndexChanged += (_, _) => _brigade.ItemsSource = _module.SelectedItem is ModuleLocation module
            ? _allBrigades.Where(x => x.ModuleId == module.ModuleId).ToList() : _allBrigades;
        var refresh = new Button { Text = "Actualizar lista" };
        refresh.Clicked += async (_, _) => await RefreshAsync();
        _deleteAll.Clicked += async (_, _) => await DeleteFilteredAsync();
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
                    _status, _role, _email, refresh, _deleteAll, _message, _list
                    , new Label { Text = "Correos administrativos autorizados", FontSize = 20, FontAttributes = FontAttributes.Bold },
                    new Label { Text = "SySO y Mantenimiento autorizan aquí los correos y vínculos antes del registro." },
                    _authorizedEmail, _authorizedRows, _module, _brigade,
                    ActionButton("Guardar correo autorizado", SaveAuthorizedAsync),
                    ActionButton("Limpiar formulario", () => { ClearAuthorized(); return Task.CompletedTask; }), _authorizedList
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
            var users = await ListFilteredAsync();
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
            var auth = await _api.ListAuthorizedEmailsAsync();
            // Los catálogos se consultan con los mismos permisos administrativos.
            var modules = await _diana.GetAsync<List<ModuleLocation>>("locations/modules");
            _module.ItemsSource = modules;
            if (_module.ItemDisplayBinding is null) _module.ItemDisplayBinding = new Binding(nameof(ModuleLocation.Name));
            _module.SelectedItem = null;
            var brigades = await _diana.GetAsync<List<BrigadeView>>("brigades");
            _brigade.ItemsSource = _allBrigades = brigades;
            if (_brigade.ItemDisplayBinding is null) _brigade.ItemDisplayBinding = new Binding(nameof(BrigadeView.Name));
            _authorized = auth;
            var list = _authorizedList;
            list.Clear();
            foreach (var item in auth)
            {
                var line = new HorizontalStackLayout { Spacing = 6 };
                line.Add(new Label { Text = $"{item.Email} · {string.Join(", ", item.Roles)}" , VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.StartAndExpand });
                var edit = new Button { Text = "Editar" }; edit.Clicked += (_, _) => EditAuthorized(item); line.Add(edit);
                var delete = new Button { Text = "Eliminar" }; delete.Clicked += async (_, _) => { await _api.DeleteAuthorizedEmailAsync(item.AuthorizedEmailId); await RefreshAsync(); }; line.Add(delete);
                list.Add(line);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            _message.Text = ex is HttpRequestException ? "No se pudo conectar con la API." : ex.Message;
        }
    }

    private Button ActionButton(string text, Func<Task> action) { var button = new Button { Text = text }; button.Clicked += async (_, _) => { try { await action(); } catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { _message.Text = ex.Message; } }; return button; }
    private async Task SaveAuthorizedAsync()
    {
        var roles = _authorizedRoles.Where(x => x.Value.IsChecked).Select(x => x.Key).ToArray();
        if (roles.Length == 0) throw new InvalidOperationException("Selecciona al menos un rol autorizado.");
        var moduleId = (_module.SelectedItem as ModuleLocation)?.ModuleId;
        var brigadeId = (_brigade.SelectedItem as BrigadeView)?.BrigadeId;
        await _api.SaveAuthorizedEmailAsync(_editingAuthorizedId,
            new AuthorizedEmailInput(_authorizedEmail.Text, roles, moduleId, brigadeId));
        ClearAuthorized(); await RefreshAsync(); _message.Text = "Correo autorizado guardado.";
    }
    private void EditAuthorized(AuthorizedEmailView item)
    {
        _editingAuthorizedId = item.AuthorizedEmailId; _authorizedEmail.Text = item.Email;
        foreach (var (role, check) in _authorizedRoles) check.IsChecked = item.Roles.Contains(role);
        _module.SelectedItem = (_module.ItemsSource as System.Collections.IEnumerable)?.Cast<object>().OfType<ModuleLocation>().FirstOrDefault(x => x.ModuleId == item.ModuleId);
        _brigade.SelectedItem = (_brigade.ItemsSource as System.Collections.IEnumerable)?.Cast<object>().OfType<BrigadeView>().FirstOrDefault(x => x.BrigadeId == item.BrigadeId);
    }
    private void ClearAuthorized() { _editingAuthorizedId = null; _authorizedEmail.Text = string.Empty; foreach (var check in _authorizedRoles.Values) check.IsChecked = false; _module.SelectedItem = _brigade.SelectedItem = null; }

    private Task<IReadOnlyList<UserView>> ListFilteredAsync() => _api.ListAsync(
        (UserStatusFilter)Math.Max(0, _status.SelectedIndex),
        Roles[Math.Max(0, _role.SelectedIndex)].Role, _email.Text);

    private async Task DeleteFilteredAsync()
    {
        _deleteAll.IsEnabled = false;
        try
        {
            var users = await ListFilteredAsync();
            var inactive = users.Where(user => !user.IsActive).ToArray();
            var activeCount = users.Count - inactive.Length;
            if (inactive.Length == 0)
            {
                await DisplayAlertAsync("Eliminar Todos",
                    $"El filtro muestra 0 cuentas inactivas y {activeCount} activas.", "Aceptar");
                return;
            }

            if (!await DisplayAlertAsync("Eliminar Todos",
                $"Se eliminarán {inactive.Length} cuentas inactivas del filtro. Cuentas activas protegidas: {activeCount}.",
                "Eliminar cuentas inactivas", "Cancelar")) return;

            var deleted = 0;
            foreach (var user in inactive)
            {
                try
                {
                    await _api.DeleteAsync(user.UserId);
                    deleted++;
                }
                catch (InvalidOperationException) { }
                catch (HttpRequestException) { break; }
            }

            await RefreshAsync();
            _message.Text = $"Cuentas eliminadas: {deleted} de {inactive.Length}.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            _message.Text = ex.Message;
        }
        finally
        {
            _deleteAll.IsEnabled = true;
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
