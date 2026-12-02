using System.Text.Json;
using PRE_EMERGENCIAS_APP_MOVIL.Services;
using Univalle.Emergencias.Contracts.Locations;

namespace PRE_EMERGENCIAS_APP_MOVIL.Diana;

/// <summary>Mapa global: se actualiza mientras haya incendios abiertos y el servidor autorice al encargado de turno.</summary>
public sealed class FireLocationMapPage : ContentPage
{
    private readonly DianaApiClient api;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);
    private readonly WebView map = new() { BackgroundColor = Color.FromArgb("#E8EEF3") };
    private readonly Label status = new() { Text = "Conectando con el mapa...", FontSize = 14 };
    private readonly VerticalStackLayout people = new() { Spacing = 5 };
    private readonly Button refresh = new() { Text = "Actualizar ahora" };
    private CancellationTokenSource? polling;
    private bool mapLoaded;
    private string? pendingLocations;
    private bool loading;

    public FireLocationMapPage(DianaApiClient api)
    {
        this.api = api;
        Title = "Mapa de ubicaciones";

        var layout = new Grid
        {
            Padding = 16,
            RowSpacing = 10,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(new GridLength(2, GridUnitType.Star)),
                new RowDefinition(new GridLength(1, GridUnitType.Star))
            }
        };
        var heading = new Label
        {
            Text = "Ubicaciones durante incendios",
            FontSize = 22,
            FontAttributes = FontAttributes.Bold
        };
        var header = new VerticalStackLayout { Spacing = 6, Children = { heading, status, refresh } };
        Grid.SetRow(header, 0);
        layout.Add(header);
        Grid.SetRow(map, 1);
        layout.Add(map);
        var listTitle = new Label { Text = "Última ubicación recibida", FontAttributes = FontAttributes.Bold };
        var list = new ScrollView { Content = new VerticalStackLayout { Spacing = 6, Children = { listTitle, people } } };
        Grid.SetRow(list, 2);
        layout.Add(list);
        Content = layout;
        refresh.Clicked += async (_, _) => await RefreshAsync();
        map.Navigated += OnMapNavigated;
        map.Source = new HtmlWebViewSource { Html = MapHtml };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        polling?.Cancel();
        polling = new CancellationTokenSource();
        _ = PollAsync(polling);
    }

    protected override void OnDisappearing()
    {
        polling?.Cancel();
        polling = null;
        base.OnDisappearing();
    }

    private async Task PollAsync(CancellationTokenSource source)
    {
        var ct = source.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await RefreshAsync(ct);
                await Task.Delay(RefreshInterval, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (polling == source) polling = null;
            source.Dispose();
        }
    }

    private async Task RefreshAsync(CancellationToken ct = default)
    {
        if (loading) return;
        loading = true;
        refresh.IsEnabled = false;
        try
        {
            var response = await api.GetAsync<FireLocationMapResponse>(FireLocationRoutes.Map);
            if (!response.IsTrackingActive)
            {
                status.Text = "No hay incendios abiertos. El rastreo está detenido y el mapa no muestra ubicaciones.";
            }
            else if (response.Locations.Length == 0)
            {
                status.Text = $"Hay {response.ActiveFireCount} incendio(s) abierto(s); todavía no se compartieron ubicaciones.";
            }
            else
            {
                status.Text = $"{response.Locations.Length} persona(s) con ubicación compartida · " +
                    $"{response.ActiveFireCount} incendio(s) abierto(s) · actualizado {DateTime.Now:HH:mm:ss}.";
            }

            var json = JsonSerializer.Serialize(response.Locations, Json);
            await SendLocationsToMapAsync(json);
            people.Clear();
            foreach (var point in response.Locations)
            {
                var localTime = point.ReceivedAtUtc.ToLocalTime();
                people.Add(new Label
                {
                    Text = $"●  {point.Username} · {localTime:dd/MM HH:mm:ss}\n    {point.Latitude:F5}, {point.Longitude:F5}",
                    TextColor = Color.FromArgb("#174A7E")
                });
            }
            if (response.Locations.Length == 0)
                people.Add(new Label { Text = "No hay puntos para mostrar." });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            status.Text = ex.Message;
            people.Clear();
            await SendLocationsToMapAsync("[]");
        }
        finally
        {
            loading = false;
            refresh.IsEnabled = true;
        }
    }

    private async Task SendLocationsToMapAsync(string json)
    {
        pendingLocations = json;
        if (!mapLoaded) return;
        try { await map.EvaluateJavaScriptAsync($"window.updateFireLocations({json});"); }
        catch (InvalidOperationException) { mapLoaded = false; }
    }

    private async void OnMapNavigated(object? sender, WebNavigatedEventArgs e)
    {
        mapLoaded = e.Result == WebNavigationResult.Success;
        if (!mapLoaded)
        {
            status.Text = "No se pudo cargar OpenFreeMap. Revisa tu conexión a internet.";
            return;
        }
        if (pendingLocations is { } json) await SendLocationsToMapAsync(json);
    }

    private const string MapHtml = """
        <!doctype html>
        <html lang="es">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1" />
          <link href="https://unpkg.com/maplibre-gl@6.20.0/dist/maplibre-gl.css" rel="stylesheet" />
          <style>
            html, body, #map { width: 100%; height: 100%; margin: 0; padding: 0; overflow: hidden; }
            .person-marker { width: 17px; height: 17px; border-radius: 50%; background: #1677ff;
              border: 3px solid white; box-shadow: 0 1px 7px rgba(0,0,0,.55); }
            .maplibregl-popup-content { font: 14px system-ui, sans-serif; }
          </style>
          <script src="https://unpkg.com/maplibre-gl@6.20.0/dist/maplibre-gl.js"></script>
        </head>
        <body>
          <div id="map" aria-label="Mapa de ubicaciones compartidas"></div>
          <script>
            const markers = new Map();
            let didFit = false;
            let mapReady = false;
            let queuedLocations = null;
            const map = new maplibregl.Map({
              container: 'map',
              style: 'https://tiles.openfreemap.org/styles/liberty',
              center: [-66.1568, -17.3935],
              zoom: 13
            });
            map.addControl(new maplibregl.NavigationControl(), 'top-right');
            map.on('load', () => {
              mapReady = true;
              if (queuedLocations !== null) window.updateFireLocations(queuedLocations);
            });
            window.updateFireLocations = function(points) {
              if (!mapReady) {
                queuedLocations = points;
                return;
              }
              const visible = new Set();
              const bounds = new maplibregl.LngLatBounds();
              for (const point of points) {
                visible.add(point.userId);
                const coordinates = [point.longitude, point.latitude];
                let marker = markers.get(point.userId);
                if (!marker) {
                  const element = document.createElement('div');
                  element.className = 'person-marker';
                  element.setAttribute('aria-label', point.username);
                  const popup = new maplibregl.Popup({ offset: 14 }).setText(point.username +
                    ' · última ubicación ' + new Date(point.receivedAtUtc).toLocaleString());
                  marker = new maplibregl.Marker({ element }).setPopup(popup).addTo(map);
                  markers.set(point.userId, marker);
                } else {
                  marker.setPopup(new maplibregl.Popup({ offset: 14 }).setText(point.username +
                    ' · última ubicación ' + new Date(point.receivedAtUtc).toLocaleString()));
                }
                marker.setLngLat(coordinates);
                bounds.extend(coordinates);
              }
              for (const [id, marker] of markers) {
                if (!visible.has(id)) { marker.remove(); markers.delete(id); }
              }
              if (!didFit && points.length > 0) {
                if (points.length === 1) map.setCenter([points[0].longitude, points[0].latitude]);
                else map.fitBounds(bounds, { padding: 48, maxZoom: 16 });
                didFit = true;
              }
              if (points.length === 0) didFit = false;
            };
          </script>
        </body>
        </html>
        """;
}
