using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Locations;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

public sealed class LocationsPage : DianaPage
{
    private readonly Entry code = new() { Placeholder = "Código del módulo", MaxLength = 30 };
    private readonly Entry name = new() { Placeholder = "Nombre del módulo", MaxLength = 150 };
    private readonly Entry floorName = new() { Placeholder = "Nombre del piso", MaxLength = 100 };
    private readonly Label selection = new() { Text = "Selecciona un módulo para consultar sus pisos." };
    private readonly VerticalStackLayout modules = new() { Spacing = 8 };
    private readonly Label brigadeInfo = new();
    private readonly VerticalStackLayout floors = new() { Spacing = 8 };
    private readonly List<View> moduleCreationControls = [];
    private readonly List<View> floorCreationControls = [];
    private ModuleLocation? selectedModule;
    public LocationsPage(DianaApiClient api, IDianaMobileSession session) : base(api, session, "Módulos y pisos", PermissionCodes.ManageLocations) {
        Form.Add(Action("Actualizar", LoadAsync)); Form.Add(Heading("Estructura de módulos")); Form.Add(modules);
        Form.Add(new Label { Text = "El primer líder autorizado registra una vez el módulo, sus pisos y su brigada. Las estructuras existentes se consultan; no se recrean ni se desactivan." });
        moduleCreationControls.Add(code); moduleCreationControls.Add(name); Form.Add(code); Form.Add(name);
        var createModule = Action("Crear módulo inicial", SaveModule); moduleCreationControls.Add(createModule); Form.Add(createModule);
        Form.Add(Heading("Brigada del módulo")); Form.Add(brigadeInfo);
        Form.Add(Heading("Pisos")); Form.Add(selection); Form.Add(floors); Form.Add(floorName);
        floorName.Placeholder = "Pisos iniciales (separados por coma)";
        floorCreationControls.Add(floorName);
        var saveFloors = Action("Guardar pisos iniciales", SaveFloor); floorCreationControls.Add(saveFloors); Form.Add(saveFloors);
    }
    protected override async Task LoadAsync() {
        var rows = await Api.GetAsync<List<ModuleLocation>>("locations/modules"); modules.Clear();
        foreach (var row in rows) modules.Add(Action($"{row.Code} · {row.Name}", async () => {
            selectedModule = row; code.Text = name.Text = ""; floorName.Text = ""; await LoadFloors();
        }));
        if (rows.Count == 0) modules.Add(new Label { Text = "No hay módulos registrados." });
        foreach (var control in moduleCreationControls) control.IsVisible = rows.Count == 0;
        foreach (var control in floorCreationControls) control.IsVisible = false;
        if (selectedModule is not null) selectedModule = rows.SingleOrDefault(x => x.ModuleId == selectedModule.ModuleId);
        await LoadFloors();
    }
    private async Task LoadFloors() {
        floors.Clear(); brigadeInfo.Text = "";
        if (selectedModule is null) { selection.Text = "Selecciona un módulo."; return; }
        selection.Text = selectedModule.Name;
        var rows = await Api.GetAsync<List<FloorLocation>>($"locations/modules/{selectedModule.ModuleId}/floors");
        foreach (var row in rows) floors.Add(new Label { Text = row.Name, Margin = new Thickness(6) });
        if (rows.Count == 0) floors.Add(new Label { Text = "Este módulo no tiene pisos registrados." });
        foreach (var control in floorCreationControls) control.IsVisible = rows.Count == 0;
        var user = await Session.GetCurrentAsync();
        if (user?.Permissions.Contains(PermissionCodes.ManageBrigades) != true) return;
        if (!selectedModule.IsActive) { brigadeInfo.Text = "Módulo inactivo. Se conserva el historial de asignaciones."; return; }
        try {
            var status = await Api.GetAsync<ModuleBrigadeStatus>($"brigades/modules/{selectedModule.ModuleId}/leader");
            brigadeInfo.Text = status.Leader is null ? "Este módulo no tiene un líder activo asignado." :
                $"Brigada: {status.Leader.BrigadeName}\nLíder: {status.Leader.LeaderName}\n" +
                string.Join("\n", status.Leader.Members.Select(m => $"{m.DisplayName} · {m.Specialty}"));
        } catch (InvalidOperationException ex) { brigadeInfo.Text = ex.Message; }
    }
    private async Task SaveModule() {
        var input = new ModuleInput(Required(code, "el código", 30), Required(name, "el nombre", 150));
        var existing = await Api.GetAsync<List<ModuleLocation>>("locations/modules");
        if (existing.Count > 0) throw new InvalidOperationException("La estructura institucional ya existe y no se puede recrear.");
        await Api.SendAsync(HttpMethod.Post, "locations/modules", input);
        var created = await Api.GetAsync<List<ModuleLocation>>("locations/modules");
        selectedModule = created.SingleOrDefault(x => x.Code == input.Code.Trim().ToUpperInvariant());
        code.Text = name.Text = ""; await LoadAsync(); Status.Text = "Módulo inicial creado. Añade sus pisos y luego registra la brigada autorizada.";
    }
    private async Task SaveFloor() {
        if (selectedModule is null) throw new InvalidOperationException("Selecciona o crea el módulo inicial.");
        var existing = await Api.GetAsync<List<FloorLocation>>($"locations/modules/{selectedModule.ModuleId}/floors");
        if (existing.Count > 0) throw new InvalidOperationException("Los pisos iniciales ya están registrados y se conservan.");
        var names = (floorName.Text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0 || names.Any(x => x.Length > 100)) throw new InvalidOperationException("Escribe uno o más nombres de piso (máximo 100 caracteres cada uno). Sepáralos con coma.");
        foreach (var item in names) await Api.SendAsync(HttpMethod.Post, $"locations/modules/{selectedModule.ModuleId}/floors", new FloorInput(item));
        floorName.Text = ""; await LoadFloors(); Status.Text = "Pisos iniciales guardados.";
    }
}
