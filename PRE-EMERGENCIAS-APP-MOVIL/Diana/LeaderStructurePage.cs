using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Locations;
using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

public sealed class LeaderStructurePage(DianaApiClient api, IDianaMobileSession session)
    : DianaPage(api, session, "Módulo y Miembros", PermissionCodes.ReceiveNotifications, leader: true)
{
    private sealed record Team(Guid BrigadeId, string Name);
    private sealed record SpecialtyTask(Guid IncidentId, string Specialty, string Result, DateTimeOffset? RecordedAtUtc);
    private sealed record Structure(Guid? ModuleId, string ModuleCode, ModuleLocation? Module, FloorLocation[] Floors,
        Team? Brigade, BrigadeMemberView[] Members, SpecialtyTask[] Tasks);
    private sealed record Candidate(Guid UserId, string Username, string Email, string Specialty);
    private readonly VerticalStackLayout candidates = new() { Spacing = 8 };

    protected override async Task LoadAsync()
    {
        var info = await Api.GetAsync<Structure>("structure/mine");
        Form.Clear();
        var count = new Entry { Placeholder = "Cantidad de pisos (1 a 1000)", Keyboard = Keyboard.Numeric };
        if (info.Brigade is null)
        {
            var name = new Entry { Placeholder = "Nombre del módulo", MaxLength = 150 };
            Form.Add(name);
            Form.Add(count);
            Form.Add(Action("Crear módulo", async () =>
            {
                await Api.SendAsync(HttpMethod.Post, "structure/mine", new
                {
                    ModuleName = Required(name, "el módulo", 150),
                    FloorCount = ReadCount(count)
                });
                await LoadAsync();
            }));
            return;
        }

        Form.Add(Heading(info.Module?.Name ?? info.ModuleCode));
        Form.Add(new Label { Text = $"Pisos activos: {info.Floors.Length}" });
        count.Text = info.Floors.Length.ToString();
        Form.Add(count);
        Form.Add(Action("Actualizar cantidad de pisos", async () =>
        {
            await Api.SendAsync(HttpMethod.Put, $"structure/mine/floors/{ReadCount(count)}");
            await LoadAsync();
        }));
        Form.Add(Heading("Miembros"));
        foreach (var member in info.Members)
        {
            Form.Add(new Label { Text = $"{member.DisplayName} · {member.Specialty}" });
            Form.Add(Action("Quitar del módulo", async () =>
            {
                if (!await DisplayAlertAsync("Quitar del módulo", $"¿Desvincular a {member.DisplayName}?", "Quitar", "Cancelar")) return;
                await ChangeMemberAsync(HttpMethod.Delete, member.UserId);
            }));
        }

        var search = new Entry { Placeholder = "Buscar brigadista por usuario o correo" };
        candidates.Clear();
        Form.Add(search);
        Form.Add(Action("Buscar brigadistas disponibles", async () =>
        {
            var available = await Api.GetAsync<Candidate[]>($"structure/mine/available?search={Uri.EscapeDataString(search.Text?.Trim() ?? "")}");
            candidates.Clear();
            if (available.Length == 0) candidates.Add(new Label { Text = "No hay brigadistas disponibles." });
            foreach (var person in available)
            {
                candidates.Add(new Label { Text = $"{person.Username} · {person.Email} · {person.Specialty}" });
                candidates.Add(Action("Agregar al módulo", () => ChangeMemberAsync(HttpMethod.Put, person.UserId)));
            }
        }));
        Form.Add(candidates);

        foreach (var group in info.Tasks.GroupBy(task => task.IncidentId))
        {
            Form.Add(Heading($"Convocatoria {group.Key}"));
            if (info.ModuleId is Guid moduleId)
                Form.Add(Action("Avisar a todos los miembros", async () =>
                {
                    await Api.SendAsync(HttpMethod.Post, $"coordination/{group.Key}/modules/{moduleId}/notify-members");
                    Status.Text = "Aviso registrado.";
                }));
            foreach (var task in group)
            {
                var button = Action($"{task.Specialty} · {task.Result}", async () =>
                {
                    await Api.SendAsync(HttpMethod.Post,
                        $"coordination/{task.IncidentId}/modules/{info.ModuleId}/specialties/{Uri.EscapeDataString(task.Specialty)}");
                    await LoadAsync();
                });
                button.IsEnabled = task.RecordedAtUtc is null;
                Form.Add(button);
            }
        }
    }

    private async Task ChangeMemberAsync(HttpMethod method, Guid userId)
    {
        await Api.SendAsync(method, $"structure/mine/members/{userId}");
        await LoadAsync();
    }

    private static int ReadCount(Entry entry) =>
        int.TryParse(entry.Text, out var count) && count is >= 1 and <= 1000
            ? count : throw new InvalidOperationException("Ingresa una cantidad de pisos entre 1 y 1000.");
}
