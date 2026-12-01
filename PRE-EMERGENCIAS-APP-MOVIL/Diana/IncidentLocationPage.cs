using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices.Sensors;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Locations;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

[QueryProperty(nameof(IncidentId), "incidentId")]
public sealed class IncidentLocationPage : ContentPage
{
    private readonly DianaApiClient api;
    private readonly IDianaMobileSession session;
    private readonly Button start = new() { Text = "Compartir ubicación", IsEnabled = false };
    private readonly Button stop = new() { Text = "Detener", IsEnabled = false };
    private readonly Button refresh = new() { Text = "Consultar últimas ubicaciones", IsVisible = false };
    private readonly Label status = new();
    private readonly VerticalStackLayout rows = new() { Spacing = 8 };
    private Window? observedWindow;
    private CancellationTokenSource? sharing;
    private Task? publisher;
    private bool foreground;
    private bool visible;
    private bool stopping;
    private bool requestingPermission;
    public Guid IncidentId { get; set; }

    public IncidentLocationPage(DianaApiClient api, IDianaMobileSession session)
    {
        this.api = api;
        this.session = session;
        Title = "Ubicación del incidente";
        Content = new ScrollView { Content = new VerticalStackLayout
        {
            Padding = 24, Spacing = 12,
            Children = { new Label { Text = "Comparte tu última ubicación de forma voluntaria mientras esta pantalla esté abierta." },
                start, stop, refresh, status, rows }
        } };
        start.Clicked += async (_, _) => await StartAsync();
        stop.Clicked += async (_, _) => await StopAsync(LiveLocationStopReason.Stopped);
        refresh.Clicked += async (_, _) => await RefreshAsync();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        visible = foreground = true;
        observedWindow = Window;
        if (observedWindow is not null)
        {
            observedWindow.Activated += OnActivated;
            observedWindow.Deactivated += OnDeactivated;
            observedWindow.Stopped += OnDeactivated;
        }
        UpdateButtons();
        var user = await session.GetCurrentAsync();
        refresh.IsVisible = user is { IsActive: true, Role: UserRole.SySO or UserRole.Mantenimiento };
    }

    protected override void OnDisappearing()
    {
        visible = foreground = false;
        if (observedWindow is not null)
        {
            observedWindow.Activated -= OnActivated;
            observedWindow.Deactivated -= OnDeactivated;
            observedWindow.Stopped -= OnDeactivated;
            observedWindow = null;
        }
        _ = StopAsync(LiveLocationStopReason.Background);
        base.OnDisappearing();
    }

    private void OnActivated(object? sender, EventArgs e) { foreground = true; UpdateButtons(); }
    private void OnDeactivated(object? sender, EventArgs e)
    {
        foreground = false;
        _ = StopAsync(LiveLocationStopReason.Background);
    }

    private async Task StartAsync()
    {
        if (requestingPermission) return;
        requestingPermission = true;
        UpdateButtons();
        try
        {
            if (!await DisplayAlertAsync("Compartir ubicación", "SySO o Mantenimiento podrán consultar tu último punto para este incidente.", "Compartir", "Cancelar")) return;
            var permission = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            if (permission != PermissionStatus.Granted)
            {
                status.Text = "Permiso de ubicación rechazado.";
                return;
            }
            if (!visible || !foreground || IncidentId == Guid.Empty || sharing is not null || stopping) return;
            requestingPermission = false;
            sharing = new CancellationTokenSource();
            publisher = PublishAsync(sharing.Token);
            await publisher;
            if (sharing is not null && !stopping) await StopAsync(LiveLocationStopReason.Stopped);
        }
        catch (Exception ex) when (ex is PermissionException or FeatureNotSupportedException or InvalidOperationException)
        { status.Text = ex.Message; }
        finally { requestingPermission = false; UpdateButtons(); }
    }

    private async Task PublishAsync(CancellationToken ct)
    {
        try
        {
            UpdateButtons();
            while (!ct.IsCancellationRequested && foreground && visible)
            {
                if (await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() != PermissionStatus.Granted)
                {
                    status.Text = "Se retiró el permiso de ubicación.";
                    return;
                }
                var position = await Geolocation.Default.GetLocationAsync(
                    new GeolocationRequest(GeolocationAccuracy.Medium, TimeSpan.FromSeconds(10)), ct);
                if (ct.IsCancellationRequested || !foreground || !visible) return;
                if (position is not null)
                {
                    await ApiSendAsync(position);
                    status.Text = $"Última ubicación compartida a las {DateTime.Now:HH:mm:ss}.";
                }
                else status.Text = "No se obtuvo una ubicación. Se volverá a intentar.";
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or FeatureNotSupportedException
            or FeatureNotEnabledException or PermissionException or OperationCanceledException)
        { status.Text = ex.Message; }
    }

    private Task ApiSendAsync(Location point) => api.SendAsync(HttpMethod.Put, LiveLocationRoutes.Mine(IncidentId),
        new ShareLiveLocationRequest(point.Latitude, point.Longitude, point.Accuracy, point.Timestamp, Consent: true, Foreground: true));

    private async Task StopAsync(LiveLocationStopReason reason)
    {
        if (sharing is null || stopping) { UpdateButtons(); return; }
        stopping = true;
        var source = sharing;
        source.Cancel();
        UpdateButtons();
        try
        {
            if (publisher is not null) await publisher;
            await api.SendAsync(HttpMethod.Delete, $"{LiveLocationRoutes.Mine(IncidentId)}?reason={reason}");
            status.Text = "Ubicación detenida.";
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or OperationCanceledException)
        { status.Text = "Se detuvo la captura. No se pudo confirmar la detención con el servidor."; }
        finally
        {
            source.Dispose();
            sharing = null;
            publisher = null;
            stopping = false;
            UpdateButtons();
        }
    }

    private async Task RefreshAsync()
    {
        refresh.IsEnabled = false;
        try
        {
            var points = await api.GetAsync<LiveLocationView[]>(LiveLocationRoutes.ForIncident(IncidentId));
            rows.Clear();
            if (points.Length == 0) rows.Add(new Label { Text = "Todavía no hay ubicaciones compartidas." });
            foreach (var point in points)
            {
                var time = point.ReceivedAtUtc.ToOffset(TimeSpan.FromHours(-4));
                rows.Add(new Label { Text = $"{point.Username} · {time:dd/MM HH:mm:ss}\n{point.Latitude:F5}, {point.Longitude:F5}\n{(point.IsStale ? "Desactualizada" : "Vigente")} · {point.StatusMessage}" });
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException)
        { status.Text = ex.Message; }
        finally { refresh.IsEnabled = true; }
    }

    private void UpdateButtons()
    {
        start.IsEnabled = visible && foreground && !stopping && !requestingPermission && sharing is null && IncidentId != Guid.Empty;
        stop.IsEnabled = sharing is not null && !stopping;
    }
}
