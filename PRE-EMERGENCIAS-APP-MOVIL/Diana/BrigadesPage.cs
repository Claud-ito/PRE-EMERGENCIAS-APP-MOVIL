using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

public sealed class BrigadesPage : DianaPage
{
    private readonly VerticalStackLayout rows = new() { Spacing = 8 };
    private readonly VerticalStackLayout memberRows = new() { Spacing = 8 };
    private readonly Dictionary<Guid, (CheckBox Check, Picker Specialty)> members = [];
    private BrigadeView? selected;
    private List<BrigadeUser> users = [];
    private string[] specialties = [];
    public BrigadesPage(DianaApiClient api, IDianaMobileSession session) : base(api, session, "Brigadas y líderes", PermissionCodes.ManageBrigades) {
        Form.Add(Action("Actualizar", LoadAsync)); Form.Add(rows);
        Form.Add(Heading("Integrantes y especialidad")); Form.Add(memberRows);

        Form.Add(Action("Guardar integrantes", Save));
    }
    protected override async Task LoadAsync() {
        // No se ofrecen especialidades supuestas ni usuarios ficticios si falta una dependencia.
        specialties = await Api.GetAsync<string[]>("brigades/specialties");
        users = await Api.GetAsync<List<BrigadeUser>>("brigades/users");
        var brigades = await Api.GetAsync<List<BrigadeView>>("brigades?includeInactive=true");
        rows.Clear(); memberRows.Clear(); members.Clear();
        foreach (var row in brigades) rows.Add(Action(row.Name + (row.IsActive ? "" : " (inactiva)"), () => { Select(row); return Task.CompletedTask; }));
        if (brigades.Count == 0) rows.Add(new Label { Text = "No hay brigadas registradas." });
        foreach (var user in users) {
            var check = new CheckBox(); var specialty = new Picker { Title = "Especialidad", ItemsSource = specialties };
            var group = new VerticalStackLayout { Spacing = 4 }; group.Add(new Label { Text = user.DisplayName }); group.Add(check); group.Add(specialty);
            memberRows.Add(group); members[user.UserId] = (check, specialty);
        }
        Select(selected is null ? null : brigades.SingleOrDefault(x => x.BrigadeId == selected.BrigadeId));
    }
    private void Select(BrigadeView? brigade) {
        selected = brigade;
        foreach (var (id, controls) in members) {
            var member = brigade?.Members.SingleOrDefault(x => x.UserId == id);
            controls.Check.IsChecked = member is not null; controls.Specialty.SelectedItem = member?.Specialty;
        }
    }
    private async Task Save() {
        if (selected is { IsActive: false }) throw new InvalidOperationException("La brigada está inactiva.");
        if (selected is null) throw new InvalidOperationException("Selecciona una brigada.");
        var selectedMembers = members.Where(x => x.Value.Check.IsChecked).Select(x => new BrigadeMemberInput(x.Key, x.Value.Specialty.SelectedItem as string ?? "")).ToArray();
        if (selectedMembers.Any(x => string.IsNullOrWhiteSpace(x.Specialty))) throw new InvalidOperationException("Selecciona la especialidad de cada integrante.");
        await Api.SendAsync(HttpMethod.Put, $"brigades/{selected.BrigadeId}/members", selectedMembers);
        selected = null; await LoadAsync(); Status.Text = "Integrantes guardados.";
    }
}
