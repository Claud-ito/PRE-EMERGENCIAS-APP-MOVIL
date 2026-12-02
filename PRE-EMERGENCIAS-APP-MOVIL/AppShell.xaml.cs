using System.Text.Json;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices.Sensors;
using Microsoft.Maui.Storage;
using PRE_EMERGENCIAS_APP_MOVIL.Diana;
using PRE_EMERGENCIAS_APP_MOVIL.Identity;
using PRE_EMERGENCIAS_APP_MOVIL.Incidents;
using PRE_EMERGENCIAS_APP_MOVIL.Suggestions;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Locations;

namespace PRE_EMERGENCIAS_APP_MOVIL;

public partial class AppShell : Shell
{
    private readonly MobileSession _session;
    private readonly Tab _reportTab;
    private readonly Tab _coordinatedTab;
    private readonly Tab _dianaTab;
    private readonly Tab _usersTab;
    private readonly Tab _inboxTab;
    private readonly Coordination.CoordinationClient _coordination;
    private readonly DianaApiClient _locationApi;
    private CancellationTokenSource? _foregroundAlerts;
    private CancellationTokenSource? _fireLocationMonitor;
    private bool _active;
    private readonly Tab _turnTab;
    private readonly Tab _suggestionsTab;

    public AppShell(
        MobileSession session,
        AccountPage accountPage,
        MainPage mainPage,
        ReportIncidentPage reportIncidentPage,
        CoordinatedIncidentsPage coordinatedIncidentsPage,
        DianaMenuPage dianaMenuPage,
        UsersPage usersPage,
        Coordination.CoordinationClient coordination,
        DianaApiClient locationApi,
        Coordination.InboxPage inbox,
        Coordination.TurnPage turns,
        SuggestionsPage suggestionsPage)
    {
        InitializeComponent();
        _session = session;
        _coordination = coordination;
        _locationApi = locationApi;

        var root = new FlyoutItem { Route = "root" };
        root.Items.Add(CreateTab("Cuenta", "account", accountPage));
        root.Items.Add(CreateTab("Inicio", MobileRoutes.Home, mainPage));
        _reportTab = CreateTab("Reportar", IncidentMobileRoutes.Report, reportIncidentPage);
        _coordinatedTab = CreateTab("Incidentes", IncidentMobileRoutes.Coordinated, coordinatedIncidentsPage);
        _dianaTab = CreateTab("Catálogos y atención", "diana-menu", dianaMenuPage);
        _usersTab = CreateTab("Usuarios", "users", usersPage);
        _suggestionsTab = CreateTab("Sugerencias", "suggestions", suggestionsPage);
        _inboxTab = CreateTab("Avisos", "notifications", inbox);
        _turnTab = CreateTab("Turnos", "turns", turns);
        // Incidentes ocupa el lugar de Avisos para el encargado: así queda en la barra visible y no en «More».
        root.Items.Add(_inboxTab);
        root.Items.Add(_coordinatedTab);
        root.Items.Add(_turnTab);
        root.Items.Add(_reportTab);
        root.Items.Add(_dianaTab);
        root.Items.Add(_usersTab);
        root.Items.Add(_suggestionsTab);
        Items.Add(root);
        UpdateTabs();
        _session.Changed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            UpdateTabs();
            MonitorAlerts();
        });
        Loaded += async (_, _) =>
        {
            await _session.RestoreAsync();
            UpdateTabs();
            MonitorAlerts();
        };
    }

    public void SetWindowActive(bool active)
    {
        _active = active;
        MonitorAlerts();
    }

    /// <summary>
    /// El encargado (SySO/Mantenimiento) recibe la alerta inicial en la pestaña Incidentes, no en Avisos.
    /// Líder, brigadista y médico conservan Avisos para sus convocatorias.
    /// </summary>
    private bool UsesIncidentsTab =>
        _session.CurrentUser?.Permissions.Contains(PermissionCodes.CoordinateAssignedIncident) == true;

    private void MonitorAlerts()
    {
        _foregroundAlerts?.Cancel();
        _fireLocationMonitor?.Cancel();
        _inboxTab.Title = "Avisos";
        _coordinatedTab.Title = "Incidentes";
        if (!_active || _session.CurrentUser?.Permissions.Contains(PermissionCodes.ReceiveNotifications) != true) return;
        _foregroundAlerts = new();
        _ = WatchInboxAsync(_foregroundAlerts);
        _fireLocationMonitor = new();
        _ = WatchFireLocationsAsync(_fireLocationMonitor);
    }

    /// <summary>
    /// Consulta incendios activos mientras la app está abierta. Si la persona acepta, envía su último punto
    /// a los incendios abiertos y conserva un solo punto visible por usuario en el mapa.
    /// </summary>
    private async Task WatchFireLocationsAsync(CancellationTokenSource source)
    {
        var ct = source.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var user = _session.CurrentUser;
                    if (user is null || !user.IsActive)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), ct);
                        continue;
                    }

                    var active = await _locationApi.GetAsync<ActiveFireIncidentSet>(FireLocationRoutes.ActiveIncidents);
                    ct.ThrowIfCancellationRequested();
                    if (_session.CurrentUser?.UserId != user.UserId)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), ct);
                        continue;
                    }

                    var incidentIds = active.IncidentIds.Distinct().ToArray();
                    var stateKey = FireLocationConsentKey(user.UserId);
                    if (incidentIds.Length == 0)
                    {
                        Preferences.Default.Remove(stateKey);
                    }
                    else
                    {
                        var saved = LoadFireLocationConsent(stateKey);
                        var sameTrackingWindow = saved is not null
                            && incidentIds.Any(id => saved.IncidentIds.Contains(id));
                        if (!sameTrackingWindow)
                        {
                            var accepted = await ConfirmLocationSharingAsync(ct);
                            ct.ThrowIfCancellationRequested();
                            var permissionGranted = false;
                            if (accepted)
                            {
                                try
                                {
                                    permissionGranted = await Permissions.RequestAsync<Permissions.LocationWhenInUse>()
                                        == PermissionStatus.Granted;
                                }
                                catch (Exception ex) when (ex is PermissionException or FeatureNotSupportedException
                                    or InvalidOperationException)
                                {
                                    System.Diagnostics.Debug.WriteLine($"Permiso de ubicación: {ex.GetType().Name}");
                                }
                            }

                            saved = new FireLocationConsentState(incidentIds, permissionGranted);
                        }
                        else
                        {
                            saved = new FireLocationConsentState(
                                saved!.IncidentIds.Concat(incidentIds).Distinct().ToArray(), saved.Accepted);
                        }

                        SaveFireLocationConsent(stateKey, saved);
                        if (saved.Accepted
                            && await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() == PermissionStatus.Granted)
                        {
                            var point = await Geolocation.Default.GetLocationAsync(
                                new GeolocationRequest(GeolocationAccuracy.Medium, TimeSpan.FromSeconds(8)), ct);
                            if (point is not null && !ct.IsCancellationRequested)
                            {
                                var request = new ShareLiveLocationRequest(point.Latitude, point.Longitude,
                                    point.Accuracy, point.Timestamp, Consent: true, Foreground: true);
                                foreach (var incidentId in incidentIds)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    try
                                    {
                                        await _locationApi.SendAsync(HttpMethod.Put,
                                            FireLocationRoutes.Mine(incidentId), request);
                                    }
                                    catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
                                    {
                                        System.Diagnostics.Debug.WriteLine($"Envío de ubicación: {ex.GetType().Name}");
                                    }
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException
                    or JsonException or FeatureNotSupportedException or FeatureNotEnabledException or PermissionException)
                {
                    System.Diagnostics.Debug.WriteLine($"Seguimiento de incendio: {ex.GetType().Name}");
                }

                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (_fireLocationMonitor == source) _fireLocationMonitor = null;
            source.Dispose();
        }
    }

    private async Task<bool> ConfirmLocationSharingAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var page = CurrentPage;
        if (page is null) return false;

        return await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync(
            "Incendio activo",
            "¿Permites compartir tu ubicación mientras haya un incendio activo? El encargado de turno de SySO o Mantenimiento podrá verla en el mapa.",
            "Compartir ubicación", "Ahora no"));
    }

    private static string FireLocationConsentKey(Guid userId) => $"fire-location.consent.v1.{userId:N}";

    private static FireLocationConsentState? LoadFireLocationConsent(string key)
    {
        var json = Preferences.Default.Get(key, string.Empty);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<FireLocationConsentState>(json); }
        catch (JsonException) { return null; }
    }

    private static void SaveFireLocationConsent(string key, FireLocationConsentState state) =>
        Preferences.Default.Set(key, JsonSerializer.Serialize(state));

    private sealed record FireLocationConsentState(Guid[] IncidentIds, bool Accepted);

    private async Task WatchInboxAsync(CancellationTokenSource source)
    {
        var ct = source.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Cada pestaña de avisos marca sus propias entregas mientras está abierta.
                if (CurrentPage is not (Coordination.InboxPage or CoordinatedIncidentsPage))
                {
                    try
                    {
                        var items = await _coordination.GetAsync<List<Univalle.Emergencias.Contracts.Notifications.InboxItem>>(
                            "notifications/mine", ct);
                        ct.ThrowIfCancellationRequested();
                        var pending = items.FirstOrDefault(x => x.DeliveryStatus == "Pending");
                        var unread = items.Count(x => x.ReadAtUtc == null);
                        var incidents = UsesIncidentsTab;
                        var tab = incidents ? _coordinatedTab : _inboxTab;
                        var name = incidents ? "Incidentes" : "Avisos";
                        tab.Title = unread == 0 ? name : $"{name} ({unread})";
                        if (pending is not null && CurrentPage is { } page
                            && page is not (Coordination.InboxPage or CoordinatedIncidentsPage))
                        {
                            var title = pending.Type switch { "incident.auto" => "Convocatoria AUTO", "incident.manual" => "Convocatoria manual", "incident.specialty" => "Aviso a la especialidad", _ => "Alerta inicial" };
                            var open = await page.DisplayAlertAsync(title, "Hay un incidente nuevo que requiere tu atención.",
                                incidents ? "Ver incidente" : "Ver avisos", "Cerrar");
                            ct.ThrowIfCancellationRequested();
                            await _coordination.ChangeAsync(HttpMethod.Patch, $"notifications/{pending.EventId}/delivered", ct: ct);
                            if (open) CurrentItem.CurrentItem = tab;
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        System.Diagnostics.Debug.WriteLine($"Consulta de avisos: {ex.GetType().Name}");
                    }
                }
                else
                {
                    (UsesIncidentsTab ? _coordinatedTab : _inboxTab).Title = UsesIncidentsTab ? "Incidentes" : "Avisos";
                }
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { if (_foregroundAlerts == source) _foregroundAlerts = null; source.Dispose(); }
    }

    private void UpdateTabs()
    {
        var user = _session.CurrentUser;
        _inboxTab.IsVisible = user?.Permissions.Contains(PermissionCodes.ReceiveNotifications) == true
            && user.Permissions.Contains(PermissionCodes.CoordinateAssignedIncident) != true;
        _turnTab.IsVisible = user?.Permissions.Contains(PermissionCodes.ConfigureOwnAvailability) == true;
        _reportTab.IsVisible = user?.Permissions.Contains(PermissionCodes.ReportIncident) == true;
        _coordinatedTab.IsVisible =
            user?.Permissions.Contains(PermissionCodes.CoordinateAssignedIncident) == true;
        _dianaTab.IsVisible = user?.Role is UserRole.LiderBrigada or UserRole.Brigadista || user?.Permissions.Any(permission =>
            permission is PermissionCodes.ManageLocations
                or PermissionCodes.ManageBrigades
                or PermissionCodes.ManageSupportContacts
                or PermissionCodes.RecordInjury) == true;
        _usersTab.IsVisible = user?.Permissions.Contains(PermissionCodes.ManageUsers) == true;
        _suggestionsTab.IsVisible =
            user?.Permissions.Contains(PermissionCodes.ReadSuggestions) == true;
    }

    private static Tab CreateTab(string title, string route, Page page)
    {
        var tab = new Tab { Title = title };
        tab.Items.Add(new ShellContent { Title = title, Route = route, Content = page });
        return tab;
    }
}
