using PRE_EMERGENCIAS_APP_MOVIL.Services;
using PRE_EMERGENCIAS_APP_MOVIL.Coordination;
using Univalle.Emergencias.Contracts.Turns;
using Univalle.Emergencias.Contracts.Locations;
using Univalle.Emergencias.Contracts.Incidents;

namespace PRE_EMERGENCIAS_APP_MOVIL.Incidents;

/// <summary>
/// AL-02: seguimiento mínimo del coordinador; muestra cada incidente activo y sus aportes.
/// La reevaluación y las órdenes completas pertenecen a RF12 (Sprint 3).
/// </summary>
public partial class CoordinatedIncidentsPage : ContentPage
{
    private readonly IncidentApiClient _api;
    private bool _loading;

    private readonly CoordinationClient coordination;
    private readonly IDispatcherTimer timer;

    public CoordinatedIncidentsPage(IncidentApiClient api, CoordinationClient coordination)
    {
        InitializeComponent();
        _api = api;
        this.coordination = coordination;
        timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(5);
        timer.Tick += async (_, _) => await LoadAsync();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        timer.Start();
        await LoadAsync();
    }

    protected override void OnDisappearing() { timer.Stop(); base.OnDisappearing(); }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await LoadAsync();
        Refresher.IsRefreshing = false;
    }

    private async Task LoadAsync()
    {
        if (_loading)
        {
            return;
        }

        _loading = true;

        StatusLabel.Text = "Consultando...";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var result = await _api.GetAssignedAsync(timeout.Token);
            IncidentsLayout.Children.Clear();
            if (!result.Succeeded)
            {
                StatusLabel.Text = result.Failure == ApiFailureKind.Forbidden
                    ? "Tu rol no coordina incidentes."
                    : result.Message;
                return;
            }

            var incidents = result.Value!;
            StatusLabel.Text = incidents.Count == 0
                ? "No tienes incidentes activos asignados."
                : $"{incidents.Count} incidente(s) activo(s). Actualizado {DateTime.Now:HH:mm:ss}.";
            var calls = await coordination.GetAsync<List<CalloutView>>("coordination/callouts?activeOnly=true", timeout.Token);
            var modules = await coordination.GetAsync<List<ModuleLocation>>("locations/modules", timeout.Token);
            foreach (var incident in incidents)
            {
                IncidentsLayout.Children.Add(BuildIncidentCard(incident, calls, modules));
            }
        }
        catch (Exception ex) { StatusLabel.Text = ex.Message; }
        finally
        {

            _loading = false;
        }
    }

    private Border BuildIncidentCard(CoordinatedIncidentView incident, List<CalloutView> calls, List<ModuleLocation> modules)
    {
        var content = new VerticalStackLayout { Spacing = 6 };
        content.Children.Add(new Label
        {
            Text = $"{TypeName(incident.Type)} · {incident.ModuleName}, {incident.FloorName}",
            FontAttributes = FontAttributes.Bold,
            FontSize = 17
        });
        content.Children.Add(new Label
        {
            Text = $"Abierto {incident.OpenedAtUtc.ToLocalTime():dd/MM HH:mm:ss} · {incident.ReportCount} aporte(s)"
        });

        foreach (var report in incident.Reports.OrderBy(report => report.ReportedAtUtc))
        {
            var line = $"{report.ReportedAtUtc.ToLocalTime():HH:mm:ss} · {SeverityName(report.PreliminarySeverity)}"
                + (report.IsInitial ? " · reporte inicial" : string.Empty)
                + $" · informante {report.ReporterUserId.ToString()[..8]}";
            if (!string.IsNullOrWhiteSpace(report.Details))
            {
                line += $"\n“{report.Details}”";
            }

            content.Children.Add(new Label { Text = line, FontSize = 13, Margin = new Thickness(8, 0, 0, 0) });
        }

        var targets = calls.Where(x => x.IncidentId == incident.IncidentId).ToDictionary(x => x.ModuleId);
        void Action(string label, string route, bool enabled)
        {
            var button = new Button { Text = label, IsEnabled = enabled };
            button.Clicked += async (_, _) => {
                button.IsEnabled = false;
                try { await coordination.ChangeAsync(HttpMethod.Post, route); await LoadAsync(); }
                catch (Exception ex) { StatusLabel.Text = ex.Message; button.IsEnabled = true; }
            };
            content.Add(button);
        }
        var registered = targets.TryGetValue(incident.ModuleId, out var initial);
        Action(registered ? $"Convocatoria {initial!.Channel} registrada" : "Convocar a la brigada",
            $"coordination/{incident.IncidentId}/manual", !registered);
        if (registered)
            foreach (var module in modules.Where(x => x.ModuleId != incident.ModuleId))
                Action((targets.ContainsKey(module.ModuleId) ? "Convocada · " : "Ampliar a ") + module.Name,
                    $"coordination/{incident.IncidentId}/modules/{module.ModuleId}", !targets.ContainsKey(module.ModuleId));
        return new Border { Padding = 14, Content = content };
    }

    private static string TypeName(IncidentType type) => type switch
    {
        IncidentType.Incendio => "Incendio",
        IncidentType.PrimerosAuxilios => "Primeros auxilios",
        _ => type.ToString()
    };

    private static string SeverityName(PreliminarySeverity severity) => severity switch
    {
        PreliminarySeverity.Leve => "Leve",
        PreliminarySeverity.Grave => "Grave",
        PreliminarySeverity.MuyGrave => "Muy grave",
        _ => severity.ToString()
    };
}
