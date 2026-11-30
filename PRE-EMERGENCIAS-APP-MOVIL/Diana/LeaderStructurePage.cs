using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Locations;
using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

public sealed class LeaderStructurePage(DianaApiClient api, IDianaMobileSession session)
    : DianaPage(api, session, "Mi brigada", PermissionCodes.ReceiveNotifications, leader: true)
{
    private sealed record Team(Guid BrigadeId, string Name);
    private sealed record SpecialtyTask(Guid IncidentId, string Specialty, string Result, DateTimeOffset? RecordedAtUtc);
    private sealed record Structure(Guid? ModuleId, string ModuleCode, ModuleLocation? Module, FloorLocation[] Floors,
        Team? Brigade, BrigadeMemberView[] Members, SpecialtyTask[] Tasks);

    protected override async Task LoadAsync()
    {
        Form.Clear();
        var info = await Api.GetAsync<Structure>("structure/mine");
        Form.Add(Heading(info.Module?.Name ?? info.ModuleCode));
        if (info.Brigade is null)
        {
            var code = new Entry { Placeholder = "Código del módulo", MaxLength = 30, Text = info.ModuleCode };
            if (string.IsNullOrWhiteSpace(info.ModuleCode)) Form.Add(code);
            var name = new Entry { Placeholder = "Nombre del módulo", MaxLength = 150 };
            var brigade = new Entry { Placeholder = "Nombre de la brigada", MaxLength = 150 };
            var floors = new Editor { Placeholder = "Un piso por línea" };
            Form.Add(name); Form.Add(brigade); Form.Add(floors);
            Form.Add(Action("Crear módulo, pisos y brigada", async () => {
                await Api.SendAsync(HttpMethod.Post, "structure/mine", new {
                    ModuleCode = Required(code, "el código", 30), ModuleName = Required(name, "el módulo", 150), BrigadeName = Required(brigade, "la brigada", 150),
                    Floors = (floors.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                });
                await LoadAsync();
            }));
            return;
        }
        Form.Add(Heading(info.Brigade.Name));
        Form.Add(new Label { Text = string.Join(", ", info.Floors.Select(x => x.Name)) });
        Form.Add(Heading("Integrantes oficiales"));
        foreach (var member in info.Members) Form.Add(new Label { Text = $"{member.DisplayName} · {member.Specialty}" });
        foreach (var group in info.Tasks.GroupBy(x => x.IncidentId))
        {
            Form.Add(Heading($"Convocatoria {group.Key}"));
            foreach (var task in group)
            {
                var button = Action($"{task.Specialty} · {task.Result}", async () => {
                    await Api.SendAsync(HttpMethod.Post,
                        $"coordination/{task.IncidentId}/modules/{info.ModuleId}/specialties/{Uri.EscapeDataString(task.Specialty)}");
                    await LoadAsync();
                });
                button.IsEnabled = task.RecordedAtUtc is null;
                Form.Add(button);
            }
        }
    }
}
