using Univalle.Emergencias.Contracts.Identity;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

public sealed class ResponderModulePage(DianaApiClient api, IDianaMobileSession session)
    : DianaPage(api, session, "Mi Módulo", PermissionCodes.ReceiveNotifications, responder: true)
{
    private sealed record ModuleOption(Guid? ModuleId, string Name);
    private sealed record Assignment(Guid ModuleId, string Name);
    private sealed record PersonalModule(Assignment? Assignment, string? Specialty);
    private sealed record Options(ModuleOption[] Modules, string[] Specialties);

    protected override async Task LoadAsync()
    {
        var current = await Api.GetAsync<PersonalModule>("structure/responder/mine");
        Form.Clear();
        Form.Add(Heading(current.Assignment?.Name ?? "Sin módulo asignado"));
        if (current.Specialty is not null)
        {
            Form.Add(new Label { Text = $"Especialidad: {current.Specialty}" });
            Form.Add(Action("Actualizar", LoadAsync));
            return;
        }

        var options = await Api.GetAsync<Options>("structure/responder/options");
        var modules = new Picker
        {
            Title = "Módulo", ItemsSource = new[] { new ModuleOption(null, "Ninguno") }.Concat(options.Modules).ToArray(),
            ItemDisplayBinding = new Binding(nameof(ModuleOption.Name)), SelectedIndex = 0
        };
        var specialties = new Picker { Title = "Especialidad", ItemsSource = options.Specialties };
        Form.Add(modules);
        Form.Add(specialties);
        Form.Add(Action("Guardar selección", async () =>
        {
            if (modules.SelectedItem is not ModuleOption module || specialties.SelectedItem is not string specialty)
                throw new InvalidOperationException("Elige un módulo o Ninguno y selecciona tu especialidad.");
            await Api.SendAsync(HttpMethod.Put, "structure/responder/mine", new { module.ModuleId, Specialty = specialty });
            await LoadAsync();
        }));
    }
}
