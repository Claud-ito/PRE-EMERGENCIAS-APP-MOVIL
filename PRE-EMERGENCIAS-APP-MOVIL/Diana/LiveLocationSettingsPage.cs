using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Locations;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

public sealed class LiveLocationSettingsPage(DianaApiClient api, IDianaMobileSession session)
    : DianaPage(api, session, "Ubicaciones", PermissionCodes.CoordinateAssignedIncident)
{
    protected override async Task LoadAsync()
    {
        var settings = await Api.GetAsync<LocationSettingsView>(LiveLocationRoutes.Settings);
        Form.Clear();
        Form.Add(new Label { Text = "Minutos para marcar una posición como desactualizada (1 a 60)." });
        var minutes = new Entry { Keyboard = Keyboard.Numeric, Text = settings.StaleAfterMinutes.ToString() };
        Form.Add(minutes);
        Form.Add(Action("Guardar umbral", async () =>
        {
            if (!int.TryParse(minutes.Text, out var value) ||
                value is < LiveLocationRules.MinStaleAfterMinutes or > LiveLocationRules.MaxStaleAfterMinutes)
                throw new InvalidOperationException("Ingresa un valor entre 1 y 60 minutos.");
            await Api.SendAsync(HttpMethod.Put, LiveLocationRoutes.Settings, new UpdateLocationSettingsRequest(value));
            Status.Text = "Umbral de ubicación guardado.";
        }));
    }
}
