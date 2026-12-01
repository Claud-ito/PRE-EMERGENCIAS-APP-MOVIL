using Microsoft.Maui.ApplicationModel;
using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Identity;

public sealed class AccountPage : ContentPage
{
    private readonly MobileSession _session;
    private readonly UserApiClient _api;
    private readonly Entry _username = new() { Placeholder = "Correo", Keyboard = Keyboard.Email };
    private readonly Entry _password = new() { Placeholder = "Contraseña", IsPassword = true };
    private readonly Entry _registrationEmail = new() { Placeholder = "Correo electrónico", Keyboard = Keyboard.Email };
    private readonly Entry _newUsername = new() { Placeholder = "Nombre de usuario", MaxLength = 80 };
    private readonly Entry _newPassword = new() { Placeholder = "Contraseña", IsPassword = true };
    private readonly Picker _kind = new() { Title = "Tipo de cuenta" };
    private readonly Picker _role = new() { Title = "Rol autorizado" };
    private readonly Entry _code = new() { Placeholder = "Código de verificación", Keyboard = Keyboard.Numeric, MaxLength = 6 };
    private readonly Label _profile = new() { FontSize = 18 };
    private readonly Label _status = new() { HorizontalTextAlignment = TextAlignment.Center };
    private readonly Button _login = new() { Text = "Ingresar" };
    private readonly Button _register = new() { Text = "Enviar código de registro" };
    private readonly Button _verify = new() { Text = "Confirmar código" };
    private readonly Button _resend = new() { Text = "Reenviar código" };
    private readonly Button _changeStatus = new();
    private readonly Button _logout = new() { Text = "Cerrar sesión" };
    private readonly Button _restore = new() { Text = "Comprobar sesión guardada" };

    private string? _pendingEmail;
    private DateTimeOffset _resendAt;
    private bool _resending;
    private readonly Label _upgrade = new()
    {
        Text = "Para pasar de Comunidad a Administrativa, marca tu cuenta como Inactiva. Pide a SySO o Mantenimiento que la elimine y autorice tu correo institucional. Luego regístrate de nuevo como Administrativa."
    };

    private static readonly UserRole[] AdministrativeRoles = [UserRole.SySO, UserRole.Mantenimiento, UserRole.LiderBrigada, UserRole.Brigadista, UserRole.Medico];
    public AccountPage(MobileSession session, UserApiClient api)
    {
        _session = session;
        _api = api;
        Title = "Cuenta";
        _login.Clicked += OnLoginClicked;
        _logout.Clicked += OnLogoutClicked;
        _restore.Clicked += OnRestoreClicked;
        _kind.Items.Add("Comunidad"); _kind.Items.Add("Administrativo"); _kind.SelectedIndex = 0;
        foreach (var role in AdministrativeRoles) _role.Items.Add(role.ToString());
        _kind.SelectedIndexChanged += (_, _) => Update();
        _registrationEmail.TextChanged += (_, _) => Update();
        _role.SelectedIndexChanged += (_, _) => { _pendingEmail = null; Update(); };
        Dispatcher.StartTimer(TimeSpan.FromSeconds(1), () =>
        {
            UpdateCodeControls();
            return true;
        });
        _register.Clicked += OnRegisterClicked; _verify.Clicked += OnVerifyClicked; _resend.Clicked += OnResendClicked;
        _changeStatus.Clicked += async (_, _) => await ChangeStatusAsync();
        _session.Changed += () => MainThread.BeginInvokeOnMainThread(Update);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 36),
                Spacing = 16,
                Children =
                {
                    new Label { Text = "Acceso", FontSize = 26, FontAttributes = FontAttributes.Bold },
                    _profile, _username, _password, _login,
                    new Label { Text = "Crear cuenta", FontSize = 20, FontAttributes = FontAttributes.Bold },
                    _registrationEmail, _newUsername, _newPassword, _kind, _role, _register, _code, _verify, _resend,
                    _logout, _restore, _changeStatus, _upgrade, _status
                }
            }
        };
        Update();
    }

    private async void OnRegisterClicked(object? sender, EventArgs e)
    {
        var isAdmin = _kind.SelectedIndex == 1;
        var email = _registrationEmail.Text?.Trim() ?? "";
        if (isAdmin && !email.EndsWith("@univalle.edu", StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlertAsync("Correo institucional", "Usa un correo institucional UNIVALLE terminado en @univalle.edu.", "Aceptar");
            return;
        }
        if (isAdmin && _role.SelectedIndex < 0)
        {
            await DisplayAlertAsync("Rol administrativo", "Selecciona el rol que SySO o Mantenimiento autorizó para tu correo.", "Aceptar");
            return;
        }

        _register.IsEnabled = false;
        try
        {
            var result = await _session.BeginRegistrationAsync(email, _newUsername.Text, _newPassword.Text,
                isAdmin ? AccountKind.Administrativo : AccountKind.Comunidad,
                isAdmin ? AdministrativeRoles[_role.SelectedIndex] : null);
            if (result.SignedIn)
            {
                _username.Text = email;
                _registrationEmail.Text = _newUsername.Text = _newPassword.Text = _password.Text = _code.Text = string.Empty;
            }
            else if (result.Succeeded && isAdmin)
            {
                _pendingEmail = email;
                _resendAt = result.ResendAvailableAtUtc ?? DateTimeOffset.UtcNow.AddMinutes(1);
            }
            await ShowRegistrationResultAsync(result);
        }
        finally
        {
            _register.IsEnabled = true;
            Update();
        }
    }

    private async void OnVerifyClicked(object? sender, EventArgs e)
    {
        if (_pendingEmail is not { } email || !_verify.IsVisible) return;
        _verify.IsEnabled = false;
        try
        {
            var result = await _session.VerifyRegistrationAsync(email, _code.Text);
            if (result.Succeeded)
            {
                _pendingEmail = null;
                _username.Text = email;
                _registrationEmail.Text = _newUsername.Text = _newPassword.Text = _password.Text = _code.Text = string.Empty;
            }
            await ShowRegistrationResultAsync(result);
        }
        finally
        {
            _verify.IsEnabled = true;
            Update();
        }
    }

    private async void OnResendClicked(object? sender, EventArgs e)
    {
        if (_pendingEmail is not { } email || !_resend.IsVisible || _resending || _resendAt > DateTimeOffset.UtcNow) return;
        _resending = true;
        UpdateCodeControls();
        try
        {
            var result = await _session.ResendRegistrationCodeAsync(email);
            if (result.Succeeded) _resendAt = result.ResendAvailableAtUtc ?? DateTimeOffset.UtcNow.AddMinutes(1);
            await ShowRegistrationResultAsync(result);
        }
        finally
        {
            _resending = false;
            UpdateCodeControls();
        }
    }

    private async Task ShowRegistrationResultAsync(MobileLoginResult result)
    {
        if (result.Succeeded) _status.Text = result.Message;
        else await DisplayAlertAsync("No se pudo completar el registro", result.Message, "Aceptar");
    }

    private void UpdateCodeControls()
    {
        var administrative = _session.CurrentUser is null && _kind.SelectedIndex == 1;
        var pending = administrative && _pendingEmail is not null &&
            string.Equals(_pendingEmail, _registrationEmail.Text?.Trim(), StringComparison.OrdinalIgnoreCase);
        _code.IsVisible = _verify.IsVisible = _resend.IsVisible = pending;
        var seconds = Math.Max(0, (int)Math.Ceiling((_resendAt - DateTimeOffset.UtcNow).TotalSeconds));
        _register.IsVisible = _session.CurrentUser is null && !pending;
        _resend.IsEnabled = pending && !_resending && seconds == 0;
        _resend.Text = seconds == 0 ? "Reenviar código" : $"Reenviar código ({seconds} s)";
        _register.Text = administrative ? "Enviar código de registro" : "Crear cuenta Comunidad";
    }

    private async Task ChangeStatusAsync()
    {
        if (_session.CurrentUser is null) return;
        try
        {
            var active = !_session.CurrentUser.IsActive;
            var user = await _api.UpdateMyStatusAsync(active);
            _status.Text = $"Tu cuenta ahora está {(user.IsActive ? "Activa" : "Inactiva")}. La inactividad no bloquea el ingreso.";
            await _session.RestoreAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { _status.Text = ex.Message; }
    }

    private async void OnLoginClicked(object? sender, EventArgs e)
    {
        _login.IsEnabled = false;
        _status.Text = "Comprobando cuenta...";
        try
        {
            var result = await _session.LoginAsync(_username.Text, _password.Text);
            _status.Text = result.Message;
            if (result.Succeeded) _password.Text = string.Empty;
        }
        finally
        {
            _login.IsEnabled = true;
        }
    }

    private async void OnLogoutClicked(object? sender, EventArgs e)
    {
        _logout.IsEnabled = false;
        await _session.SignOutAsync();
        _status.Text = "Sesión cerrada.";
        _logout.IsEnabled = true;
    }

    private async void OnRestoreClicked(object? sender, EventArgs e)
    {
        _restore.IsEnabled = false;
        var restored = await _session.RestoreAsync();
        _status.Text = restored ? "Sesión activa." : "No se pudo recuperar una sesión activa.";
        _restore.IsEnabled = true;
    }

    private void Update()
    {
        var user = _session.CurrentUser;
        var signedIn = user is not null;
        _profile.Text = signedIn
            ? $"{_session.DisplayName} · {user!.Role}"
            : "Ingresa con tu cuenta para usar el sistema.";
        _username.IsVisible = !signedIn;
        _password.IsVisible = !signedIn;
        _login.IsVisible = !signedIn;
        _registrationEmail.IsVisible = _newUsername.IsVisible = _newPassword.IsVisible = _kind.IsVisible = !signedIn;
        _role.IsVisible = !signedIn && _kind.SelectedIndex == 1;
        UpdateCodeControls();
        _upgrade.IsVisible = user?.Role == UserRole.ComunidadTestigo;
        _changeStatus.IsVisible = signedIn;
        _changeStatus.Text = signedIn && user!.IsActive ? "Marcar mi cuenta Inactiva" : "Marcar mi cuenta Activa";
        _logout.IsVisible = signedIn;
        _restore.IsVisible = !signedIn;
    }
}
