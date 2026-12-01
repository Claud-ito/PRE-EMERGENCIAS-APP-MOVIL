using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Univalle.Emergencias.Tests;

/// <summary>
/// Arranca la API real (sin servidores de fondo ni base de datos) y comprueba que cada controlador
/// se puede construir. Evita que un servicio sin registrar llegue a la app como un error 500.
/// </summary>
public sealed class ApiCompositionTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public void EveryControllerCanBeCreated(string environment)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("ConnectionStrings:DefaultConnection",
                "Server=127.0.0.1,1;Database=Composicion;User Id=x;Password=x;TrustServerCertificate=True");
            builder.UseSetting("Email:Smtp:Host", "smtp.example.test");
            builder.UseSetting("Email:Smtp:FromAddress", "emergencias@univalle.edu");
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        });
        using var scope = factory.Services.CreateScope();
        var actions = scope.ServiceProvider.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Select(x => x.ControllerTypeInfo.AsType()).Distinct().ToList();
        Assert.NotEmpty(actions);
        var failures = new List<string>();
        foreach (var controller in actions)
        {
            try { ActivatorUtilities.CreateInstance(scope.ServiceProvider, controller); }
            catch (InvalidOperationException ex) { failures.Add($"{controller.Name}: {ex.Message}"); }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
