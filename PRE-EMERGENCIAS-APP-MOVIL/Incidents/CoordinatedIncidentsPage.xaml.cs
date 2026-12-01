using PRE_EMERGENCIAS_APP_MOVIL.Coordination;
using PRE_EMERGENCIAS_APP_MOVIL.Identity;
using PRE_EMERGENCIAS_APP_MOVIL.Services;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Notifications;
using Univalle.Emergencias.Contracts.Turns;
using Univalle.Emergencias.Contracts.Reports;

namespace PRE_EMERGENCIAS_APP_MOVIL.Incidents;

/// <summary>
/// Pestaña Incidentes del encargado (RF08 + RF09). Reúne lo que antes estaba en Avisos, Mis incidentes y Turnos:
/// una tarjeta por incidente con la alerta inicial en la cabecera, un contador de aportes nuevos,
/// el historial de aportes al tocarla, la convocatoria al líder y el relevo.
/// La reevaluación y las órdenes completas pertenecen a RF12 (Sprint 3).
/// </summary>
public partial class CoordinatedIncidentsPage : ContentPage
{
    private static readonly TimeSpan Bolivia = TimeSpan.FromHours(-4);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly IncidentApiClient _api;
    private readonly CoordinationClient _coordination;
    private readonly MobileSession _session;
    private readonly HashSet<Guid> _expanded = [];
    private readonly Dictionary<Guid, CoordinatorOption> _selectedRecipient = [];

    private List<CoordinatedIncidentView> _incidents = [];
    private List<InboxItem> _alerts = [];
    private List<HandoffView> _handoffs = [];
    private List<CoordinatorOption> _coordinators = [];
    private List<Univalle.Emergencias.Contracts.Locations.ModuleLocation> _modules = [];
    private List<CalloutView> _calls = [];
    private List<IncidentFinalReportCard> _finalReports = [];
    private Guid? _coordinatorsFor;
    private string? _renderedSignature;
    private CancellationTokenSource? _polling;
    private bool _visible;
    private bool _busy;

    public CoordinatedIncidentsPage(IncidentApiClient api, CoordinationClient coordination, MobileSession session)
    {
        InitializeComponent();
        _api = api;
        _coordination = coordination;
        _session = session;
        _session.Changed += () => Dispatcher.Dispatch(() =>
        {
            _expanded.Clear();
            _selectedRecipient.Clear();
            _incidents = [];
            _alerts = [];
            _handoffs = [];
            _finalReports = [];
            _renderedSignature = null;
            HandoffsLayout.Children.Clear();
            IncidentsLayout.Children.Clear();
            FinalReportsLayout.Children.Clear();
            StatusLabel.Text = MessageLabel.Text = string.Empty;
            Restart();
        });
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        Restart();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        Restart();
        base.OnDisappearing();
    }

    private async void OnRefreshing(object? sender, EventArgs e)
    {
        await LoadAsync(force: true);
        Refresher.IsRefreshing = false;
    }

    private void Restart()
    {
        _polling?.Cancel();
        if (_visible && _session.CurrentUser is not null)
        {
            _polling = new CancellationTokenSource();
            _ = PollAsync(_polling);
        }
    }

    /// <summary>Consulta periódica mientras la pestaña está visible: un aporte o caso nuevo aparece sin tocar nada.</summary>
    private async Task PollAsync(CancellationTokenSource source)
    {
        var ct = source.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await LoadAsync(force: false, ct);
                await Task.Delay(PollInterval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (_polling == source) _polling = null;
            source.Dispose();
        }
    }

    private async Task LoadAsync(bool force, CancellationToken ct = default)
    {
        var user = _session.CurrentUser?.UserId;
        if (user is null) return;
        if (_busy)
        {
            if (!force) return;
            // Una acción del usuario espera a que termine la consulta periódica en curso.
            while (_busy) await Task.Delay(100, ct);
        }
        _busy = true;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var result = await _api.GetAssignedAsync(timeout.Token);
            if (!result.Succeeded)
            {
                StatusLabel.Text = result.Failure == ApiFailureKind.Forbidden
                    ? "Tu rol no coordina incidentes."
                    : result.Message;
                return;
            }

            var calls = await _coordination.GetAsync<List<CalloutView>>("coordination/callouts?activeOnly=true", timeout.Token);
            var modules = await _coordination.GetAsync<List<Univalle.Emergencias.Contracts.Locations.ModuleLocation>>("locations/modules", timeout.Token);
            var alerts = await _coordination.GetAsync<List<InboxItem>>("notifications/mine", timeout.Token);
            var handoffs = await _coordination.GetAsync<List<HandoffView>>("coordination/handoffs", timeout.Token);
            var finalReports = await _coordination.GetAsync<List<IncidentFinalReportCard>>("incident-reports", timeout.Token);
            if (_coordinatorsFor != user)
            {
                _coordinators = await _coordination.GetAsync<List<CoordinatorOption>>("coordination/coordinators", timeout.Token);
                _coordinatorsFor = user;
            }

            if (user != _session.CurrentUser?.UserId) return;
            _calls = calls;
            _modules = modules;
            _incidents = result.Value!;
            _alerts = alerts.Where(x => x.Type == IncidentNotificationTypes.InitialAlert).ToList();
            _handoffs = handoffs;
            _finalReports = finalReports;

            // La alerta inicial ya está a la vista en esta pestaña: se registra como entregada.
            foreach (var pending in _alerts.Where(x => x.DeliveryStatus == "Pending"))
                await _coordination.ChangeAsync(HttpMethod.Patch, $"notifications/{pending.EventId}/delivered", ct: timeout.Token);

            Render(force);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException)
        {
            StatusLabel.Text = ex is InvalidOperationException ? ex.Message : "No se pudo conectar con la API.";
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Redibuja solo si cambiaron los datos, para no perder lo que el usuario está eligiendo.</summary>
    private void Render(bool force)
    {
        var signature = string.Join("|", _incidents.Select(x =>
                $"{x.IncidentId}:{x.ReportCount}:{x.CalloutAtUtc}:{x.AutoDueAtUtc}:{Unread(x) is not null}:{NewReports(x)}:{_expanded.Contains(x.IncidentId)}"))
            + "#" + string.Join("|", _calls.Select(x => $"{x.IncidentId}:{x.ModuleId}"))
            + "#" + string.Join("|", _modules.Select(x => $"{x.ModuleId}:{x.Name}"))
            + "#" + string.Join("|", _handoffs.Select(x => $"{x.Id}:{x.AcceptedAtUtc}"))
            + "#" + string.Join("|", _finalReports.Select(x => $"{x.ReportId}:{x.UpdatedAtUtc}:{x.HasManualContent}"));
        StatusLabel.Text = _incidents.Count == 0
            ? "No tienes incidentes activos asignados."
            : $"{_incidents.Count} incidente(s) activo(s). Actualizado {DateTime.Now:HH:mm:ss}.";
        if (!force && signature == _renderedSignature) return;
        _renderedSignature = signature;

        HandoffsLayout.Children.Clear();
        var me = _session.CurrentUser?.UserId;
        var incoming = _handoffs.Where(x => x.ToUserId == me && x.AcceptedAtUtc is null).ToList();
        if (incoming.Count > 0)
        {
            HandoffsLayout.Children.Add(new Label { Text = "Relevos por aceptar", FontAttributes = FontAttributes.Bold, FontSize = 17 });
            foreach (var handoff in incoming) HandoffsLayout.Children.Add(BuildIncomingHandoff(handoff));
        }

        IncidentsLayout.Children.Clear();
        foreach (var incident in _incidents) IncidentsLayout.Children.Add(BuildCard(incident));
        FinalReportsLayout.Children.Clear();
        if (_finalReports.Count == 0) FinalReportsLayout.Children.Add(new Label { Text = "Los informes aparecen cuando termina el buzón de sugerencias del incidente." });
        foreach (var report in _finalReports) FinalReportsLayout.Children.Add(BuildFinalReportCard(report));
    }

    private Border BuildFinalReportCard(IncidentFinalReportCard card)
    {
        var body = new VerticalStackLayout { Spacing = 7 };
        body.Add(new Label { Text = $"Informe · {card.IncidentOpenedAtUtc.ToOffset(Bolivia):dd/MM/yyyy HH:mm} · {card.ModuleName}, {card.FloorName}", FontAttributes = FontAttributes.Bold, FontSize = 16 });
        body.Add(new Label { Text = card.HasManualContent ? "Borrador con contenido guardado" : "Borrador listo para completar" });
        var edit = new Button { Text = "Modificar" };
        edit.Clicked += async (_, _) => await EditFinalReportAsync(edit, card);
        var download = new Button { Text = "Descargar PDF" };
        download.Clicked += async (_, _) => await DownloadFinalReportAsync(download, card);
        var medical = new Button { Text = "Ver fichas médicas" };
        medical.Clicked += async (_, _) => await ShowMedicalSummariesAsync(medical, card);
        body.Add(edit); body.Add(download);
        body.Add(medical);
        return new Border { Padding = 14, Content = body };
    }

    private async Task EditFinalReportAsync(Button button, IncidentFinalReportCard card)
    {
        button.IsEnabled = false;
        try
        {
            var report = await _coordination.GetAsync<IncidentFinalReportView>($"incident-reports/{card.ReportId}");
            var description = new Editor { Placeholder = "Descripción", Text = report.Description, AutoSize = EditorAutoSizeOption.TextChanges, HeightRequest = 80, MaxLength = IncidentFinalReportRules.ManualFieldMaxLength };
            var consequences = new Editor { Placeholder = "Consecuencias", Text = report.Consequences, AutoSize = EditorAutoSizeOption.TextChanges, HeightRequest = 80, MaxLength = IncidentFinalReportRules.ManualFieldMaxLength };
            var cause = new Editor { Placeholder = "Causa", Text = report.Cause, AutoSize = EditorAutoSizeOption.TextChanges, HeightRequest = 80, MaxLength = IncidentFinalReportRules.ManualFieldMaxLength };
            var actions = new Editor { Placeholder = "Acciones tomadas", Text = report.ActionsTaken, AutoSize = EditorAutoSizeOption.TextChanges, HeightRequest = 80, MaxLength = IncidentFinalReportRules.ManualFieldMaxLength };
            var fields = new VerticalStackLayout { Spacing = 7 };
            fields.Add(new Label { Text = $"Datos vinculados: {report.InstitutionalContext} · {report.IncidentType} · {report.ModuleName} · {report.FloorName} · Informó: {report.ReportedByUsername ?? "Usuario histórico"} · {report.IncidentOpenedAtUtc.ToOffset(Bolivia):dd/MM/yyyy HH:mm}", FontSize = 13 });
            foreach (var person in report.InvolvedPersons) fields.Add(new Label { Text = $"{person.PatientName} · {person.Age} años · {person.DamageLevel} · {person.Injury} · Atención {person.CareType}", FontSize = 13 });
            if (report.Suggestions is { Count: > 0 })
            {
                fields.Add(new Label { Text = "Sugerencias recibidas", FontAttributes = FontAttributes.Bold });
                foreach (var suggestion in report.Suggestions)
                    fields.Add(new Label { Text = $"{suggestion.AuthorName} · {suggestion.Text}" });
            }
            if (report.MedicalReferrals is { Count: > 0 })
            {
                fields.Add(new Label { Text = "Derivaciones y contactos", FontAttributes = FontAttributes.Bold });
                foreach (var referral in report.MedicalReferrals)
                    foreach (var contact in referral.Contacts)
                        fields.Add(new Label { Text = $"{referral.Person.PatientName} · {contact.CenterName} · {contact.Responsible}" });
            }
            fields.Add(description); fields.Add(consequences); fields.Add(cause); fields.Add(actions);
            var save = new Button { Text = "Guardar campos manuales" };
            var cancel = new Button { Text = "Cancelar" };
            var modal = new ContentPage { Title = "Informe de incidente", Content = new ScrollView { Content = new VerticalStackLayout { Padding = 20, Spacing = 10, Children = { fields } } } };
            fields.Add(save); fields.Add(cancel);
            save.Clicked += async (_, _) =>
            {
                save.IsEnabled = false;
                try
                {
                    await _coordination.ChangeAsync(HttpMethod.Put, $"incident-reports/{card.ReportId}",
                        new UpdateIncidentFinalReportRequest(description.Text, consequences.Text, cause.Text, actions.Text));
                    await Navigation.PopModalAsync();
                    await LoadAsync(force: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { MessageLabel.Text = ex.Message; save.IsEnabled = true; }
            };
            cancel.Clicked += async (_, _) => await Navigation.PopModalAsync();
            await Navigation.PushModalAsync(modal);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { MessageLabel.Text = ex.Message; }
        finally { button.IsEnabled = true; }
    }

    private async Task DownloadFinalReportAsync(Button button, IncidentFinalReportCard card)
    {
        button.IsEnabled = false;
        try
        {
            var report = await _coordination.GetAsync<IncidentFinalReportView>($"incident-reports/{card.ReportId}");
            var lines = new List<string>
            {
                "## DATOS DEL INCIDENTE",
                report.Number > 0 ? $"N.º {report.Number:000000}" : $"N.º {report.ReportId}",
                $"Identificador del incidente: {report.IncidentId}",
                report.InstitutionalContext,
                $"Sitio: {report.ModuleName} · {report.FloorName}",
                $"Fecha y hora del incidente: {report.IncidentOpenedAtUtc.ToOffset(Bolivia):dd/MM/yyyy HH:mm}",
                $"Fecha y hora del informe: {report.CreatedAtUtc.ToOffset(Bolivia):dd/MM/yyyy HH:mm}",
                "## NATURALEZA Y PERSONAS ATENDIDAS",
                $"Tipo de incidente: {report.IncidentType}"
            };
            lines.AddRange(report.InvolvedPersons.Select(person =>
                $"{person.PatientName} · {person.Age} años · {person.DamageLevel} · {person.Injury} · Atención {person.CareType}"));
            foreach (var (heading, value) in new[]
            {
                ("12. INCIDENTE", report.Description),
                ("13. CONSECUENCIAS", report.Consequences),
                ("14. CAUSA", report.Cause),
                ("15. DEFENSA · ACCIONES TOMADAS", report.ActionsTaken)
            })
            {
                lines.Add($"## {heading}");
                lines.AddRange((value ?? "").Replace("\r", "").Split('\n').Select(line => " " + line));
            }
            if (report.Suggestions is { Count: > 0 })
            {
                lines.Add("## SUGERENCIAS");
                foreach (var suggestion in report.Suggestions)
                    lines.Add($" {suggestion.AuthorName} · {suggestion.Text}");
            }
            if (report.MedicalReferrals is { Count: > 0 })
            {
                lines.Add("## DERIVACIONES Y CONTACTOS");
                foreach (var referral in report.MedicalReferrals)
                    foreach (var contact in referral.Contacts)
                        lines.Add($" {referral.Person.PatientName} · {contact.CenterName} · {contact.Responsible} · {contact.ContactedAtUtc.ToOffset(Bolivia):dd/MM/yyyy HH:mm}");
            }
            lines.Add($"16. Reportado por: {report.ReportedByUsername ?? "Usuario histórico"}");
            await PrintablePdf.ShareAsync("Informe_incidente", lines, incidentForm: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { MessageLabel.Text = ex.Message; }
        finally { button.IsEnabled = true; }
    }

    private async Task ShowMedicalSummariesAsync(Button button, IncidentFinalReportCard card)
    {
        button.IsEnabled = false;
        try
        {
            var report = await _coordination.GetAsync<IncidentFinalReportView>($"incident-reports/{card.ReportId}");
            var rows = new VerticalStackLayout { Padding = 20, Spacing = 12 };
            var status = new Label();
            if (report.InvolvedPersons.Count == 0)
                rows.Add(new Label { Text = "Este incidente no tiene fichas médicas registradas." });

            foreach (var person in report.InvolvedPersons)
            {
                var damage = person.DamageLevel == Univalle.Emergencias.Contracts.Medical.InjuryDamageLevel.MedioGrave
                    ? "Medio grave" : person.DamageLevel.ToString();
                string[] lines =
                [
                    $"Nombre: {person.PatientName}",
                    $"Edad: {person.Age}",
                    $"Nivel de daño: {damage}",
                    $"Lesión: {person.Injury}",
                    $"Tipo de atención: {person.CareType}"
                ];
                var download = new Button { Text = "Descargar ficha PDF" };
                download.Clicked += async (_, _) =>
                {
                    download.IsEnabled = false;
                    status.Text = string.Empty;
                    try { await PrintablePdf.ShareAsync($"Ficha_medica_{person.InjuryRecordId}", ["FICHA MÉDICA - UNIVALLE", .. lines]); }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException) { status.Text = ex.Message; }
                    finally { download.IsEnabled = true; }
                };
                var summary = new VerticalStackLayout { Spacing = 8 };
                summary.Add(new Label { Text = string.Join("\n", lines) });
                summary.Add(download);
                rows.Add(new Border { Padding = 14, Content = summary });
            }

            var close = new Button { Text = "Cerrar" };
            close.Clicked += async (_, _) => await Navigation.PopModalAsync();
            rows.Add(status);
            rows.Add(close);
            await Navigation.PushModalAsync(new ContentPage
            {
                Title = "Fichas médicas del incidente",
                Content = new ScrollView { Content = rows }
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { MessageLabel.Text = ex.Message; }
        finally { button.IsEnabled = true; }
    }

    private Border BuildIncomingHandoff(HandoffView handoff)
    {
        var accept = new Button { Text = "Aceptar relevo" };
        accept.Clicked += async (_, _) => await ActAsync(accept,
            () => _coordination.ChangeAsync(HttpMethod.Post, $"coordination/handoffs/{handoff.Id}/accept"),
            "Relevo aceptado: el incidente ya está a tu cargo.",
            "No se pudo aceptar: el relevo ya no está vigente o el caso cambió.");
        return new Border
        {
            Padding = 12,
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    new Label { Text = $"{CoordinatorName(handoff.FromUserId)} te propone un incidente · {handoff.ProposedAtUtc.ToOffset(Bolivia):dd/MM HH:mm}" },
                    accept
                }
            }
        };
    }

    private Border BuildCard(CoordinatedIncidentView incident)
    {
        var expanded = _expanded.Contains(incident.IncidentId);
        var unread = Unread(incident);
        var newReports = NewReports(incident);

        // Cabecera: datos de la alerta inicial y contador de aportes nuevos (como una notificación).
        var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 };
        var initial = incident.Reports.FirstOrDefault(x => x.IsInitial) ?? incident.Reports.FirstOrDefault();
        var headerText = new VerticalStackLayout { Spacing = 2 };
        headerText.Children.Add(new Label
        {
            Text = $"{(expanded ? "▾" : "▸")} {TypeName(incident.Type)} · {incident.ModuleName}, {incident.FloorName}",
            FontAttributes = FontAttributes.Bold,
            FontSize = 17
        });
        headerText.Children.Add(new Label
        {
            Text = $"Alerta inicial {incident.OpenedAtUtc.ToOffset(Bolivia):dd/MM HH:mm:ss}"
                + (initial is null ? string.Empty : $" · {SeverityName(initial.PreliminarySeverity)}")
                + $" · {incident.ReportCount} aporte(s)",
            FontSize = 13
        });
        if (unread is not null)
        {
            headerText.Children.Add(new Label { Text = "Alerta nueva", TextColor = Color.FromArgb("#C62828"), FontAttributes = FontAttributes.Bold, FontSize = 13 });
        }
        header.Add(headerText, 0, 0);
        if (newReports > 0 && !expanded)
        {
            header.Add(new Border
            {
                BackgroundColor = Color.FromArgb("#25D366"),
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Padding = new Thickness(8, 2),
                VerticalOptions = LayoutOptions.Start,
                Content = new Label { Text = newReports > 99 ? "99+" : newReports.ToString(), TextColor = Colors.White, FontAttributes = FontAttributes.Bold }
            }.WithDescription($"{newReports} aportes nuevos"), 1, 0);
        }
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await ToggleAsync(incident);
        header.GestureRecognizers.Add(tap);

        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add(header);
        content.Children.Add(new Label { Text = CalloutStatus(incident), FontSize = 13 });

        // RF09: convocatoria asociada a este caso; queda deshabilitada una vez registrada.
        var callout = new Button
        {
            Text = incident.CalloutAtUtc is null ? "Convocar a la brigada" : "Convocatoria registrada ✓",
            IsEnabled = incident.CalloutAtUtc is null
        };
        callout.Clicked += async (_, _) => await ActAsync(callout,
            () => _coordination.ChangeAsync(HttpMethod.Post, $"coordination/{incident.IncidentId}/manual"),
            "Convocatoria registrada.",
            "No se pudo registrar: ya existe una convocatoria o el módulo no tiene un líder de brigada asignado.");
        content.Children.Add(callout);
        if (expanded && incident.CalloutAtUtc.HasValue)
        {
            foreach (var module in _modules.Where(x => x.ModuleId != incident.ModuleId))
            {
                var sent = _calls.Any(x => x.IncidentId == incident.IncidentId && x.ModuleId == module.ModuleId);
                var extend = new Button { Text = (sent ? "Convocada · " : "Ampliar a ") + module.Name, IsEnabled = !sent };
                extend.Clicked += async (_, _) => await ActAsync(extend,
                    () => _coordination.ChangeAsync(HttpMethod.Post, $"coordination/{incident.IncidentId}/modules/{module.ModuleId}"),
                    "Ampliación registrada.", "No se pudo convocar al módulo.");
                content.Add(extend);
            }
        }

        if (expanded)
        {
            content.Children.Add(new Label { Text = "Aportes", FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 6, 0, 0) });
            foreach (var report in incident.Reports.OrderBy(x => x.ReportedAtUtc))
                content.Children.Add(BuildReport(report));
            content.Children.Add(BuildHandoffSection(incident));
            var operations = new Button { Text = "Operaciones del incidente" };
            operations.Clicked += async (_, _) => await OpenOperationsAsync(incident.IncidentId);
            content.Add(operations);
            var location = new Button { Text = "Ubicación del incidente" };
            location.Clicked += async (_, _) => await Shell.Current.GoToAsync("incident-location",
                new ShellNavigationQueryParameters { ["incidentId"] = incident.IncidentId });
            content.Add(location);
        }

        return new Border { Padding = 14, Content = content };
    }

    private async Task OpenOperationsAsync(Guid incidentId)
    {
        var route = $"coordination/{incidentId}";
        var fields = new VerticalStackLayout { Padding = 24, Spacing = 12 };
        var modal = new ContentPage { Title = "Operaciones", Content = new ScrollView { Content = fields } };
        var status = new Label();
        fields.Add(status);
        var severity = new Picker { Title = "Gravedad", ItemsSource = Enum.GetValues<PreliminarySeverity>() };
        var instruction = new Editor { Placeholder = "Orden para el líder", MaxLength = 1000 };
        var service = new Entry { Placeholder = "Servicio de bomberos contactado", MaxLength = 200 };
        var history = new VerticalStackLayout { Spacing = 6 };
        fields.Add(severity);
        AddOperation("Registrar evaluación", "evaluations", id => severity.SelectedItem is PreliminarySeverity value
            ? new EvaluationInput(id, value) : throw new InvalidOperationException("Selecciona la gravedad."));
        fields.Add(instruction);
        AddOperation("Enviar orden", "orders", id => new OrderInput(id, RequiredOperationText(instruction.Text, "la orden")));
        fields.Add(service);
        AddOperation("Registrar llamada realizada", "fire-calls", id => new FireCallInput(id,
            RequiredOperationText(service.Text, "el servicio"), DateTimeOffset.UtcNow));
        AddOperation("Cerrar incidente", "close", _ => null, true);
        fields.Add(history);
        var back = new Button { Text = "Volver" };
        back.Clicked += async (_, _) => await Navigation.PopModalAsync();
        fields.Add(back);
        await Navigation.PushModalAsync(modal);
        try { await RefreshHistoryAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or System.Text.Json.JsonException)
        { status.Text = ex.Message; }

        void AddOperation(string title, string path, Func<Guid, object?> body, bool closesIncident = false)
        {
            var button = new Button { Text = title };
            object? pending = null;
            button.Clicked += async (_, _) =>
            {
                fields.IsEnabled = false;
                try
                {
                    if (closesIncident && !await modal.DisplayAlertAsync("Cerrar incidente", "Se inicia el plazo del buzón de sugerencias.", "Cerrar", "Cancelar")) return;
                    pending ??= body(Guid.NewGuid());
                    await _coordination.ChangeAsync(HttpMethod.Post, $"{route}/{path}", pending);
                    pending = null;
                    if (closesIncident)
                    {
                        await Navigation.PopModalAsync();
                        await LoadAsync(force: true);
                        return;
                    }
                    status.Text = "Operación registrada.";
                    await RefreshHistoryAsync();
                }
                catch (HttpRequestException) { status.Text = "Falló la conexión. Reintenta para reenviar la misma operación."; }
                catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException) { pending = null; status.Text = ex.Message; }
                finally { fields.IsEnabled = true; }
            };
            fields.Add(button);
        }

        async Task RefreshHistoryAsync()
        {
            var operations = await _coordination.GetAsync<OperationsHistory>($"{route}/operations");
            history.Clear();
            history.Add(new Label { Text = $"Gravedad inicial: {operations.InitialSeverity}" });
            foreach (var entry in operations.Entries)
            {
                var kind = entry.Kind switch { "evaluation" => "Evaluación", "order" => "Orden", "fire-call" => "Llamada a bomberos", _ => entry.Kind };
                history.Add(new Label { Text = $"{entry.RecordedAtUtc.ToOffset(Bolivia):dd/MM HH:mm} · {kind}: {entry.Text ?? entry.Severity?.ToString()}" });
            }
        }
    }

    private static string RequiredOperationText(string? value, string field) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"Completa {field}.") : value.Trim();

    private sealed record OperationsHistory(PreliminarySeverity? InitialSeverity, OperationEntry[] Entries);
    private sealed record OperationEntry(string Kind, PreliminarySeverity? Severity, string? Text, DateTimeOffset RecordedAtUtc);

    private static View BuildReport(IncidentReportView report)
    {
        var who = report.ReporterUsername ?? "Usuario histórico";
        var line = $"{report.ReportedAtUtc.ToOffset(Bolivia):HH:mm:ss} · {SeverityName(report.PreliminarySeverity)}"
            + (report.IsInitial ? " · reporte inicial" : string.Empty)
            + $"\n{who}";
        if (!string.IsNullOrWhiteSpace(report.Details)) line += $"\n“{report.Details}”";
        return new Label { Text = line, FontSize = 13, Margin = new Thickness(8, 0, 0, 0) };
    }

    private View BuildHandoffSection(CoordinatedIncidentView incident)
    {
        var section = new VerticalStackLayout { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        section.Children.Add(new Label { Text = "Relevo", FontAttributes = FontAttributes.Bold });
        var pending = _handoffs.FirstOrDefault(x => x.IncidentId == incident.IncidentId && x.AcceptedAtUtc is null);
        if (pending is not null)
        {
            section.Children.Add(new Label { Text = $"Relevo pendiente: esperando que {CoordinatorName(pending.ToUserId)} lo acepte." });
            return section;
        }

        var picker = new Picker
        {
            Title = "Encargado que recibirá el relevo",
            ItemsSource = _coordinators,
            ItemDisplayBinding = new Binding(nameof(CoordinatorOption.FullName))
        };
        if (_selectedRecipient.TryGetValue(incident.IncidentId, out var chosen))
            picker.SelectedIndex = _coordinators.FindIndex(x => x.UserId == chosen.UserId);
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedItem is CoordinatorOption option) _selectedRecipient[incident.IncidentId] = option;
        };
        var propose = new Button { Text = "Proponer relevo" };
        propose.Clicked += async (_, _) =>
        {
            if (picker.SelectedItem is not CoordinatorOption target)
            {
                MessageLabel.Text = "Elige al encargado que recibirá el relevo.";
                return;
            }
            await ActAsync(propose,
                () => _coordination.ChangeAsync(HttpMethod.Post, $"coordination/{incident.IncidentId}/handoffs", new CoordinationRecipient(target.UserId)),
                $"Relevo propuesto a {target.FullName}.",
                "No se pudo proponer: ya hay un relevo pendiente o el caso cambió.");
        };
        section.Children.Add(picker);
        section.Children.Add(propose);
        return section;
    }

    private async Task ToggleAsync(CoordinatedIncidentView incident)
    {
        if (!_expanded.Remove(incident.IncidentId))
        {
            _expanded.Add(incident.IncidentId);
            // Abrir la tarjeta es ver los aportes: el contador desaparece y la alerta inicial queda leída.
            Preferences.Default.Set(SeenKey(incident.IncidentId), incident.ReportCount);
            if (Unread(incident) is { } alert)
            {
                // La tarjeta se abre al instante; la lectura se registra en la API después.
                _alerts = _alerts.Select(x => x.EventId == alert.EventId ? x with { ReadAtUtc = DateTimeOffset.UtcNow } : x).ToList();
                Render(force: true);
                try { await _coordination.ChangeAsync(HttpMethod.Patch, $"notifications/{alert.EventId}/read"); }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { MessageLabel.Text = ex.Message; }
                return;
            }
        }
        Render(force: true);
    }

    private async Task ActAsync(Button button, Func<Task> action, string success, string conflict)
    {
        button.IsEnabled = false;
        MessageLabel.Text = string.Empty;
        try
        {
            await action();
            MessageLabel.Text = success;
            await LoadAsync(force: true);
        }
        catch (InvalidOperationException ex)
        {
            MessageLabel.Text = ex.Message.StartsWith("Hay un registro previo", StringComparison.Ordinal) ? conflict : ex.Message;
            button.IsEnabled = true;
        }
        catch (HttpRequestException)
        {
            MessageLabel.Text = "No se pudo conectar con la API.";
            button.IsEnabled = true;
        }
    }

    private InboxItem? Unread(CoordinatedIncidentView incident) =>
        _alerts.FirstOrDefault(x => x.IncidentId == incident.IncidentId && x.ReadAtUtc is null);

    private int NewReports(CoordinatedIncidentView incident) =>
        Math.Max(0, incident.ReportCount - Preferences.Default.Get(SeenKey(incident.IncidentId), 0));

    private string SeenKey(Guid incidentId) => $"incident-seen:{_session.CurrentUser?.UserId}:{incidentId}";

    private string CoordinatorName(Guid userId) =>
        _coordinators.FirstOrDefault(x => x.UserId == userId)?.FullName ?? "Otro encargado";

    private static string CalloutStatus(CoordinatedIncidentView incident)
    {
        if (incident.CalloutAtUtc is { } at)
            return $"Convocatoria {(incident.CalloutChannel == "AUTO" ? "AUTO" : "manual")} al líder registrada a las {at.ToOffset(Bolivia):HH:mm:ss}.";
        if (incident.AutoDueAtUtc is { } due)
            return $"AUTO activo: si no registras la convocatoria, se avisará al líder a las {due.ToOffset(Bolivia):HH:mm:ss}.";
        return "Sin convocatoria registrada.";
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

internal static class SemanticExtensions
{
    public static T WithDescription<T>(this T view, string description) where T : VisualElement
    {
        SemanticProperties.SetDescription(view, description);
        return view;
    }
}
