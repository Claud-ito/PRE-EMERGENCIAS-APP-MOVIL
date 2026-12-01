using PRE_EMERGENCIAS_APP_MOVIL.Identity;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Turns;
using Univalle.Emergencias.Contracts.Notifications;

namespace PRE_EMERGENCIAS_APP_MOVIL.Coordination;

public sealed class InboxPage : ContentPage
{
    private readonly CoordinationClient client;
    private readonly MobileSession session;
    private readonly VerticalStackLayout rows = new() { Spacing = 12, Padding = 16 };
    private readonly Label status = new();
    private CancellationTokenSource? polling;
    private bool visible;
    private readonly HashSet<(Guid Incident, Guid Module)> notified = [];

    public InboxPage(CoordinationClient client, MobileSession session)
    {
        this.client = client;
        this.session = session;
        Title = "Avisos";
        Content = new ScrollView { Content = rows };
        session.Changed += () => Dispatcher.Dispatch(Restart);
    }

    protected override void OnAppearing() { base.OnAppearing(); visible = true; Restart(); }
    protected override void OnDisappearing() { visible = false; Restart(); base.OnDisappearing(); }

    private void Restart()
    {
        polling?.Cancel();
        rows.Clear();
        status.Text = "";
        rows.Add(status);
        if (visible && session.CurrentUser is not null)
        {
            polling = new();
            _ = PollAsync(polling);
        }
    }

    private async Task PollAsync(CancellationTokenSource source)
    {
        var ct = source.Token;
        List<InboxItem>? previous = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var items = await client.GetAsync<List<InboxItem>>("notifications/mine", ct);
                    ct.ThrowIfCancellationRequested();
                    status.Text = items.Count == 0 ? "Sin avisos." : "";
                    if (previous is null || !items.SequenceEqual(previous))
                    {
                        rows.Clear();
                        rows.Add(status);
                        if (session.CurrentUser?.Role == UserRole.LiderBrigada) AddAutoControl(ct);
                        foreach (var item in items) AddItem(item, ct);
                        previous = items;
                    }
                    foreach (var item in items.Where(x => x.DeliveryStatus == "Pending"))
                        await client.ChangeAsync(HttpMethod.Patch, $"notifications/{item.EventId}/delivered", ct: ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { status.Text = ex.Message; }
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { if (polling == source) polling = null; source.Dispose(); }
    }

    private void AddAutoControl(CancellationToken ct)
    {
        var button = new Button { Text = "Cambiar AUTO del líder" };
        button.Clicked += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                var current = await client.GetAsync<AutoSetting>("coordination/auto", ct);
                var desired = !current.Enabled;
                if (!await DisplayAlertAsync("AUTO del líder",
                    current.Enabled ? "AUTO está activo. ¿Desactivarlo?" : "AUTO está desactivado. ¿Activarlo?",
                    desired ? "Activar" : "Desactivar", "Cancelar")) return;
                await client.ChangeAsync(HttpMethod.Put, "coordination/auto", new AutoSetting(desired), ct);
                button.Text = desired ? "AUTO del líder: activo" : "AUTO del líder: desactivado";
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { status.Text = ex.Message; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally { button.IsEnabled = true; }
        };
        rows.Add(button);
    }

    private void AddItem(InboxItem item, CancellationToken ct)
    {
        var kind = item.Type switch { "incident.auto" => "Convocatoria AUTO", "incident.manual" => "Convocatoria manual", "incident.specialty" => "Aviso a la especialidad", "incident.order" => "Orden de intervención", "incident.members" => "Aviso a la brigada", "incident.closed" => "Incidente cerrado", _ => "Alerta inicial" };
        rows.Add(new Label { Text = $"{kind} · {item.RegisteredAtUtc.ToOffset(TimeSpan.FromHours(-4)):dd/MM HH:mm:ss}\n{item.Message ?? $"Incidente {item.IncidentId}"}" });
        if (session.CurrentUser?.Role == UserRole.LiderBrigada && item.ModuleId is Guid moduleId &&
            item.Type is "incident.auto" or "incident.manual" or "incident.extended")
        {
            var key = (item.IncidentId, moduleId);
            var notify = new Button { Text = "Avisar a todos los miembros", IsEnabled = !notified.Contains(key) };
            notify.Clicked += async (_, _) =>
            {
                notify.IsEnabled = false;
                try
                {
                    await client.ChangeAsync(HttpMethod.Post, $"coordination/{item.IncidentId}/modules/{moduleId}/notify-members", ct: ct);
                    notified.Add(key);
                    notify.Text = "Aviso registrado";
                }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
                {
                    status.Text = ex.Message;
                    notify.IsEnabled = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            };
            rows.Add(notify);
        }
        if (item.Type is "incident.auto" or "incident.manual" or "incident.members" or "incident.specialty" or "incident.order")
        {
            var location = new Button { Text = "Ubicación del incidente" };
            location.Clicked += async (_, _) => await Shell.Current.GoToAsync("incident-location",
                new ShellNavigationQueryParameters { ["incidentId"] = item.IncidentId });
            rows.Add(location);
        }
        if (item.ReadAtUtc.HasValue) { rows.Add(new Label { Text = "Leído" }); return; }
        var read = new Button { Text = "Marcar como leído" };
        read.Clicked += async (_, _) =>
        {
            try { await client.ChangeAsync(HttpMethod.Patch, $"notifications/{item.EventId}/read", ct: ct); }
            catch (Exception ex) { if (!ct.IsCancellationRequested) status.Text = ex.Message; }
        };
        rows.Add(read);
    }
}
