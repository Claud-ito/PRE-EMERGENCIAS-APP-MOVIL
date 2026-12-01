using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Medical;
using PRE_EMERGENCIAS_APP_MOVIL.Services;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

/// <summary>
/// RF10 V5 (adaptación mínima a la API de fichas; el diseño final y el PDF corresponden a Diana):
/// el médico registra y actualiza las fichas con los siete campos acordados.
/// </summary>
[QueryProperty(nameof(IncidentId), "incidentId")]
public sealed class InjuryRecordsPage : DianaPage
{
    private static readonly (string Label, InjuryDamageLevel Value)[] Levels =
        [("Leve", InjuryDamageLevel.Leve), ("Medio grave", InjuryDamageLevel.MedioGrave), ("Grave", InjuryDamageLevel.Grave)];
    private static readonly (string Label, InjuryCareType Value)[] CareTypes =
        [("Externa", InjuryCareType.Externa), ("Interna", InjuryCareType.Interna)];

    private readonly Label incident = new();
    private readonly Picker incidentPicker = new() { Title = "Incidente atendido", ItemDisplayBinding = new Binding("Label") };
    private readonly Entry patientName = new() { Placeholder = "Nombre", MaxLength = InjuryRecordLimits.NameMaxLength };
    private readonly Entry career = new() { Placeholder = "Carrera (vacío = «No aplica»)", MaxLength = InjuryRecordLimits.CareerMaxLength };
    private readonly Entry age = new() { Placeholder = "Edad", Keyboard = Keyboard.Numeric };
    private readonly Picker damage = new() { Title = "Nivel de daño" };
    private readonly Entry injury = new() { Placeholder = "Lesión", MaxLength = InjuryRecordLimits.InjuryMaxLength };
    private readonly Editor description = new() { Placeholder = "Descripción de lesión", MaxLength = InjuryRecordLimits.DescriptionMaxLength, HeightRequest = 100 };
    private readonly Picker careType = new() { Title = "Tipo de atención" };
    private readonly Button save;
    private readonly VerticalStackLayout rows = new() { Spacing = 8 };
    private Guid? editingId;
    public string IncidentId { get; set; } = "";

    public InjuryRecordsPage(DianaApiClient api, IDianaMobileSession session)
        : base(api, session, "Fichas de accidentados", PermissionCodes.RecordInjury, physician: true)
    {
        foreach (var level in Levels) damage.Items.Add(level.Label);
        foreach (var care in CareTypes) careType.Items.Add(care.Label);
        incidentPicker.SelectedIndexChanged += async (_, _) => {
            if (incidentPicker.SelectedItem is not IncidentChoice choice) return;
            IncidentId = choice.Value.IncidentId.ToString(); ClearForm();
            await Run(LoadRecordsAsync);
        };
        save = Action("Guardar ficha", SaveAsync);
        Form.Add(incidentPicker); Form.Add(incident);
        Form.Add(Action("Actualizar fichas", LoadAsync));
        Form.Add(Heading("Ficha del accidentado"));
        Form.Add(patientName); Form.Add(career); Form.Add(age); Form.Add(damage);
        Form.Add(injury); Form.Add(description); Form.Add(careType);
        Form.Add(save); Form.Add(Action("Nueva ficha", () => { ClearForm(); return Task.CompletedTask; }));
        Form.Add(Heading("Fichas guardadas"));
        Form.Add(rows);
    }

    private async Task SaveAsync()
    {
        var id = GetIncident();
        if (!int.TryParse(age.Text, out var years) || years < InjuryRecordLimits.MinAge || years > InjuryRecordLimits.MaxAge)
            throw new InvalidOperationException($"La edad debe estar entre {InjuryRecordLimits.MinAge} y {InjuryRecordLimits.MaxAge}.");
        if (damage.SelectedIndex < 0) throw new InvalidOperationException("Selecciona el nivel de daño.");
        if (careType.SelectedIndex < 0) throw new InvalidOperationException("Selecciona el tipo de atención.");
        var input = new InjuryRecordInput(
            Required(patientName, "el nombre", InjuryRecordLimits.NameMaxLength),
            string.IsNullOrWhiteSpace(career.Text) ? InjuryRecordLimits.NotApplicableCareer : career.Text.Trim(),
            years, Levels[damage.SelectedIndex].Value,
            Required(injury, "la lesión", InjuryRecordLimits.InjuryMaxLength),
            string.IsNullOrWhiteSpace(description.Text)
                ? throw new InvalidOperationException("Describe la lesión.")
                : description.Text.Trim(),
            CareTypes[careType.SelectedIndex].Value);
        if (editingId is Guid recordId)
            await Api.SendAsync(HttpMethod.Put, $"incidents/{id}/injury-records/{recordId}", input);
        else
            await Api.SendAsync(HttpMethod.Post, $"incidents/{id}/injury-records", input);
        var updated = editingId is not null;
        ClearForm(); await LoadRecordsAsync();
        Status.Text = updated ? "Ficha actualizada." : "Ficha guardada.";
    }

    private Guid GetIncident() => Guid.TryParse(IncidentId, out var id) && id != Guid.Empty ? id :
        throw new InvalidOperationException("Selecciona el incidente atendido.");

    protected override async Task LoadAsync()
    {
        var cases = await Api.GetAsync<List<InjuryIncidentView>>("injury-records/incidents");
        var choices = cases.Select(x => new IncidentChoice(x,
            $"{x.ModuleName} · {x.FloorName} · {x.OpenedAtUtc.ToOffset(TimeSpan.FromHours(-4)):dd/MM/yyyy HH:mm} · {(x.Status == IncidentStatuses.Closed ? "cerrado" : "activo")}")).ToList();
        incidentPicker.ItemsSource = choices;
        incidentPicker.SelectedItem = choices.FirstOrDefault(x => x.Value.IncidentId.ToString() == IncidentId);
        if (choices.Count == 0) { rows.Clear(); incident.Text = "No hay incidentes registrados."; return; }
        await LoadRecordsAsync();
    }

    private async Task LoadRecordsAsync()
    {
        rows.Clear();
        if (!Guid.TryParse(IncidentId, out var id) || id == Guid.Empty) {
            incident.Text = "Selecciona el incidente que atendiste o evaluaste."; return;
        }
        incident.Text = (incidentPicker.SelectedItem as IncidentChoice)?.Label ?? $"Incidente: {id}";
        var records = await Api.GetAsync<List<InjuryRecordView>>($"incidents/{id}/injury-records");
        if (records.Count == 0) rows.Add(new Label { Text = "Sin fichas registradas. El incidente puede continuar sin accidentados." });
        foreach (var item in records) {
            var card = new VerticalStackLayout { Spacing = 8 };
            card.Add(new Label { Text =
                $"{item.PatientName} · {item.Age} años · {Levels.First(x => x.Value == item.DamageLevel).Label}\n" +
                $"Carrera: {item.Career}\nLesión: {item.Injury} · Atención {item.CareType}\n" +
                $"Registro (Bolivia): {item.CreatedAtUtc.ToOffset(TimeSpan.FromHours(-4)):dd/MM/yyyy HH:mm} · {item.PhysicianUsername}" });
            card.Add(Action("Modificar", async () =>
            {
                Edit(item);
                await ((ScrollView)Content).ScrollToAsync(patientName, ScrollToPosition.Start, true);
            }));
            card.Add(Action("Descargar ficha PDF", () => DownloadAsync(item)));
            rows.Add(new Border { Padding = 14, Content = card });
        }
    }

    private async Task DownloadAsync(InjuryRecordView item)
    {
        var doc = await Api.GetAsync<InjuryRecordDocument>(InjuryRecordRoutes.Document(item.IncidentId, item.InjuryRecordId));
        await PrintablePdf.ShareAsync("Ficha_medica", [
            "FICHA DE ATENCION — UNIVALLE, Santa Cruz", $"Incidente: {doc.IncidentType} · {doc.ModuleName} · {doc.FloorName}",
            $"Fecha: {doc.IncidentOpenedAtUtc.ToOffset(TimeSpan.FromHours(-4)):dd/MM/yyyy HH:mm}", $"Nombre: {doc.PatientName}",
            $"Carrera: {doc.Career ?? "No disponible"}", $"Edad: {doc.Age}", $"Nivel de daño: {doc.DamageLevel}",
            $"Lesión: {doc.Injury}", $"Descripción de lesión: {doc.InjuryDescription ?? "No disponible"}",
            $"Tipo de atención: {doc.CareType}", $"Médico: {doc.PhysicianUsername ?? "No disponible"}",
            $"Generada: {doc.GeneratedAtUtc.ToOffset(TimeSpan.FromHours(-4)):dd/MM/yyyy HH:mm}"
        ]);
    }

    private void Edit(InjuryRecordView item)
    {
        editingId = item.InjuryRecordId;
        patientName.Text = item.PatientName; career.Text = item.Career; age.Text = item.Age.ToString();
        damage.SelectedIndex = Array.FindIndex(Levels, x => x.Value == item.DamageLevel);
        injury.Text = item.Injury; description.Text = item.InjuryDescription;
        careType.SelectedIndex = Array.FindIndex(CareTypes, x => x.Value == item.CareType);
        save.Text = "Guardar cambios";
    }

    private void ClearForm()
    {
        editingId = null;
        patientName.Text = career.Text = age.Text = injury.Text = description.Text = "";
        damage.SelectedIndex = careType.SelectedIndex = -1;
        save.Text = "Guardar ficha";
    }

    private sealed record IncidentChoice(InjuryIncidentView Value, string Label);
}
