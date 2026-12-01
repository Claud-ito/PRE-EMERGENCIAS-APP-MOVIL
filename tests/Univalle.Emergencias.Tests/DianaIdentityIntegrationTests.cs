using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Incidents;
using Univalle.Emergencias.Api.Services;
using Univalle.Emergencias.Contracts.Audit;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Diana;
using Univalle.Emergencias.Contracts.Identity;
using Univalle.Emergencias.Contracts.Incidents;
using Univalle.Emergencias.Contracts.Locations;
using Univalle.Emergencias.Contracts.Medical;
using Univalle.Emergencias.Contracts.Reports;
using Univalle.Emergencias.Api.Reports;
using Microsoft.Extensions.Options;
using Univalle.Emergencias.Tests.Incidents;
using Xunit;

namespace Univalle.Emergencias.Tests;

// MVC, filtros, sesiones, directorio y persistencia reales. Solo reloj y transporte son de ensayo.
public sealed class DianaIdentityIntegrationTests
{
    [Fact]
    public async Task RealManagerSessionsMaintainCatalogsAndRejectOtherRoles()
    {
        await using var f = await DianaIdentityHost.StartAsync();
        foreach (var role in Enum.GetValues<UserRole>()) {
            await f.SignInAsync(role);
            using var response = await f.Http.GetAsync("api/v1/locations/modules");
            if (role is not (UserRole.SySO or UserRole.Mantenimiento)) {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await f.Http.GetAsync("api/v1/brigades/users")).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await f.Http.GetAsync("api/v1/support-contacts")).StatusCode);
                continue;
            }
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (module, floor, _) = await f.StructureAsync(role.ToString(), role.ToString());
            await f.SignInAsync(role);
            var contact = await f.PostAsync<SupportContactView>("api/v1/support-contacts",
                new SupportContactInput("Consultorio " + role, SupportContactKind.Consultorio, "1234567"));
            Assert.Equal(HttpStatusCode.NoContent,
                (await f.Http.PutAsJsonAsync($"api/v1/locations/floors/{floor.FloorId}", new FloorInput("Piso actualizado"), DianaIdentityHost.Json)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent,
                (await f.Http.DeleteAsync($"api/v1/support-contacts/{contact.ContactId}")).StatusCode);
            Assert.Contains(await f.GetAsync<SupportContactView[]>("api/v1/support-contacts?includeInactive=true"),
                x => x.ContactId == contact.ContactId && !x.IsActive);
            Assert.Equal(HttpStatusCode.MethodNotAllowed,
                (await f.Http.PostAsJsonAsync("api/v1/locations/modules", new ModuleInput(module.Code, "Duplicado"), DianaIdentityHost.Json)).StatusCode);
        }
    }

    [Fact]
    public async Task RealUserDirectoryResolvesBrigadeAndStopsReturningDeactivatedLeader()
    {
        await using var f = await DianaIdentityHost.StartAsync();
        await VerifyBrigadesAsync(f);
    }

    private static async Task VerifyBrigadesAsync(DianaIdentityHost f)
    {
        await f.SignInAsync(UserRole.SySO);
        var leader = await f.AddUserAsync("lider.nuevo", UserRole.LiderBrigada);
        var responder = await f.AddUserAsync("brigadista.verificado", UserRole.Brigadista);
        var member = responder.UserId;
        var directory = await f.GetAsync<BrigadeUser[]>("api/v1/brigades/users");
        Assert.Contains(directory, u => u.UserId == leader.UserId);
        Assert.DoesNotContain(directory, u => u.UserId == f.Users[UserRole.Medico]);
        var (moduleA, _, brigade) = await f.StructureAsync("A", "Módulo A", leader.Email);
        var input = new BrigadeMemberInput[] { new(member, "Evacuación") };
        Assert.Equal(HttpStatusCode.Forbidden,(await f.Http.PutAsJsonAsync($"api/v1/brigades/{brigade}/members", input)).StatusCode);
        await f.SignInAsync(responder.Email);
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.PutAsJsonAsync("api/v1/structure/responder/mine", new ResponderChoice(null, "Evacuación"))).StatusCode);
        await f.SignInAsync(leader.Email);
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.PutAsync($"api/v1/structure/mine/members/{member}", null)).StatusCode);
        var roster = await f.GetAsync<JsonElement>("api/v1/structure/mine");
        Assert.Equal(member, roster.GetProperty("members")[0].GetProperty("userId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.DeleteAsync($"api/v1/structure/mine/members/{member}")).StatusCode);
        var available = await f.GetAsync<JsonElement>("api/v1/structure/mine/available?search=verificado");
        Assert.Equal(member, available[0].GetProperty("userId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.PutAsync($"api/v1/structure/mine/members/{member}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.PutAsync("api/v1/structure/mine/floors/5", null)).StatusCode);
        Assert.Equal(5, (await f.GetAsync<JsonElement>("api/v1/structure/mine")).GetProperty("floors").GetArrayLength());
        await f.SignInAsync(responder.Email);
        var assigned = await f.GetAsync<JsonElement>("api/v1/structure/responder/mine");
        Assert.Equal(moduleA.ModuleId, assigned.GetProperty("assignment").GetProperty("moduleId").GetGuid());
        await f.SignInAsync(UserRole.SySO);
        var status = await f.GetAsync<ModuleBrigadeStatus>($"api/v1/brigades/modules/{moduleA.ModuleId}/leader");
        Assert.Equal(leader.UserId,status.Leader!.LeaderUserId);
        Assert.Equal(leader.Username,status.Leader.LeaderName);
        Assert.Contains(status.Leader.Members, m => m.UserId == member && m.Specialty == "Evacuación");
        // RF03 V5: Activa/Inactiva no cambia la brigada; solo se elimina una cuenta Inactiva.
        Assert.Equal(HttpStatusCode.Conflict, (await f.Http.DeleteAsync($"api/v1/users/{leader.UserId}")).StatusCode);
        await f.SignInAsync(leader.Email);
        await f.PutAsync<CurrentSessionResponse>(AuthRoutes.MyStatus, new UpdateMyStatusRequest(false));
        await f.SignInAsync(UserRole.SySO);
        Assert.Contains(await f.GetAsync<BrigadeUser[]>("api/v1/brigades/users"), u => u.UserId == leader.UserId);
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.DeleteAsync($"api/v1/users/{leader.UserId}")).StatusCode);
        Assert.DoesNotContain(await f.GetAsync<BrigadeUser[]>("api/v1/brigades/users"), u => u.UserId == leader.UserId);
        Assert.Null((await f.GetAsync<ModuleBrigadeStatus>($"api/v1/brigades/modules/{moduleA.ModuleId}/leader")).Leader);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await f.Http.PutAsJsonAsync($"api/v1/brigades/{brigade}/members", new BrigadeMemberInput[] {new(leader.UserId, "Evacuación")}, DianaIdentityHost.Json)).StatusCode);
        await using var scope = f.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(4, await db.Set<BrigadeModuleAssignment>().CountAsync());
        Assert.Equal(leader.UserId, (await db.Set<Brigade>().SingleAsync()).LeaderUserId);
    }

    [Fact]
    public async Task RealPhysicianSessionCreatesMultipleRecordsWithoutLeakingToOtherRoles()
    {
        await using var f = await DianaIdentityHost.StartAsync();
        await VerifyInjuriesAsync(f);
    }

    private static async Task VerifyInjuriesAsync(DianaIdentityHost f)
    {
        await f.SignInAsync(UserRole.SySO);
        var (module, floor, _) = await f.StructureAsync("MED", "Atención");
        var incident = Guid.NewGuid();
        await using (var scope = f.App.Services.CreateAsyncScope()) {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(new Incident { IncidentId = incident, ModuleId = module.ModuleId, FloorId = floor.FloorId,
                OpenedAtUtc = f.Clock.UtcNow, InitialAlertEventId = Guid.NewGuid(), ConcurrencyStamp = Guid.NewGuid() });
            await db.SaveChangesAsync();
        }
        var route = $"api/v1/incidents/{incident}/injury-records";
        var summaries = $"api/v1/incidents/{incident}/injury-summaries";
        foreach (var role in Enum.GetValues<UserRole>().Where(r => r != UserRole.Medico)) {
            await f.SignInAsync(role);
            Assert.Equal(HttpStatusCode.Forbidden, (await f.Http.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await f.Http.PostAsJsonAsync(route, MedicalSamples.Input(), DianaIdentityHost.Json)).StatusCode);
            var expected = role is UserRole.SySO or UserRole.Mantenimiento ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
            Assert.Equal(expected, (await f.Http.GetAsync(summaries)).StatusCode);
        }
        await f.SignInAsync(UserRole.Medico);
        Assert.Contains(await f.GetAsync<InjuryIncidentView[]>("api/v1/injury-records/incidents"), i => i.IncidentId == incident);
        Assert.Empty(await f.GetAsync<InjuryRecordView[]>(route));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await f.Http.PostAsJsonAsync(route, MedicalSamples.Input() with { Age = 121 }, DianaIdentityHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await f.Http.PostAsJsonAsync(route, MedicalSamples.Input() with { DamageLevel = null }, DianaIdentityHost.Json)).StatusCode);
        InjuryRecordView? first = null;
        for (var i = 0; i < 2; i++) {
            var record = await f.PostAsync<InjuryRecordView>(route, new { patientName = "Persona " + i, career = i == 0 ? "" : "Ingeniería",
                age = 20 + i, damageLevel = "MedioGrave", injury = "Esguince", injuryDescription = "Tobillo derecho",
                careType = "Interna", physicianUserId = f.Users[UserRole.SySO], createdAtUtc = DateTimeOffset.MinValue });
            Assert.Equal(f.Users[UserRole.Medico], record.PhysicianUserId);
            Assert.Equal(f.Clock.UtcNow, record.CreatedAtUtc);
            first ??= record;
        }
        Assert.Equal(InjuryRecordLimits.NotApplicableCareer, first!.Career);
        Assert.Equal(2, (await f.GetAsync<InjuryRecordView[]>(route)).Length);
        var updated = await f.PutAsync<InjuryRecordView>($"{route}/{first.InjuryRecordId}",
            MedicalSamples.Input() with { PatientName = "Persona corregida", DamageLevel = InjuryDamageLevel.Grave });
        Assert.Equal("Persona corregida", updated.PatientName);
        Assert.Equal(InjuryDamageLevel.Grave, updated.DamageLevel);
        Assert.Equal(nameof(UserRole.Medico), updated.UpdatedByUsername);
        var full = await f.GetAsync<InjuryRecordDocument>($"{route}/{first.InjuryRecordId}/document");
        Assert.False(full.IsRestrictedView);
        Assert.NotNull(full.InjuryDescription);
        Assert.Equal("Atención", full.ModuleName);
        Assert.Equal(HttpStatusCode.NotFound,
            (await f.Http.PostAsJsonAsync($"api/v1/incidents/{Guid.NewGuid()}/injury-records", MedicalSamples.Input(), DianaIdentityHost.Json)).StatusCode);

        // SySO/Mantenimiento: solo nombre, edad, nivel de daño, lesión y tipo de atención.
        await f.SignInAsync(UserRole.Mantenimiento);
        using (var raw = await f.Http.GetAsync(summaries)) {
            var json = await raw.Content.ReadAsStringAsync();
            Assert.DoesNotContain("career", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("injuryDescription", json, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, (await f.ReadAsync<InjuryRecordSummaryView[]>(raw)).Length);
        }
        var restricted = await f.GetAsync<InjuryRecordDocument>($"{route}/{first.InjuryRecordId}/document");
        Assert.True(restricted.IsRestrictedView);
        Assert.Null(restricted.Career);
        Assert.Null(restricted.InjuryDescription);
        Assert.Equal("Persona corregida", restricted.PatientName);
        await f.SignInAsync(UserRole.Brigadista);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Http.GetAsync($"{route}/{first.InjuryRecordId}/document")).StatusCode);
    }

    [Fact]
    public async Task FinalReportIsCreatedOnceWhenTheSuggestionWindowClosesAndOnlyManualFieldsChange()
    {
        await using var f = await DianaIdentityHost.StartAsync();
        await VerifyFinalReportAsync(f);
    }

    private static async Task VerifyFinalReportAsync(DianaIdentityHost f)
    {
        await f.SignInAsync(UserRole.SySO);
        var (module, floor, _) = await f.StructureAsync("INF", "Informe", floorName: "Planta baja");
        var incident = Guid.NewGuid();
        var closedAt = f.Clock.UtcNow;
        await using (var scope = f.App.Services.CreateAsyncScope()) {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Incidents.Add(new Incident { IncidentId = incident, ModuleId = module.ModuleId, FloorId = floor.FloorId,
                Type = IncidentType.PrimerosAuxilios, Status = IncidentStatuses.Closed, ClosedAtUtc = closedAt,
                OpenedAtUtc = closedAt.AddHours(-1), InitialAlertEventId = Guid.NewGuid(), ConcurrencyStamp = Guid.NewGuid() });
            db.IncidentReports.Add(new IncidentReport { ReportId = Guid.NewGuid(), IncidentId = incident,
                ReporterUserId = f.Users[UserRole.ComunidadTestigo], ClientRequestId = Guid.NewGuid(),
                Type = IncidentType.PrimerosAuxilios, ModuleId = module.ModuleId, FloorId = floor.FloorId,
                ReportedAtUtc = closedAt.AddHours(-1), IsInitial = true });
            await db.SaveChangesAsync();
        }
        await f.SignInAsync(UserRole.Medico);
        await f.PostAsync<InjuryRecordView>($"api/v1/incidents/{incident}/injury-records", MedicalSamples.Input());
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Http.GetAsync(IncidentFinalReportRoutes.Base)).StatusCode);

        // Mientras el buzón de 6 horas siga abierto no hay informe.
        await f.SignInAsync(UserRole.SySO);
        f.Clock.Now = closedAt.AddHours(6).AddMinutes(-1);
        await f.SignInAsync(UserRole.SySO);
        Assert.Empty(await f.GetAsync<IncidentFinalReportCard[]>(IncidentFinalReportRoutes.Base));
        f.Clock.Now = closedAt.AddHours(6);
        await f.SignInAsync(UserRole.SySO);
        var card = Assert.Single(await f.GetAsync<IncidentFinalReportCard[]>(IncidentFinalReportRoutes.Base));
        Assert.Equal("Informe", card.ModuleName);
        Assert.Equal("Planta baja", card.FloorName);
        Assert.False(card.HasManualContent);
        await using (var scope = f.App.Services.CreateAsyncScope())
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IncidentFinalReportService>().EnsureDueReportsAsync());
        Assert.Single(await f.GetAsync<IncidentFinalReportCard[]>(IncidentFinalReportRoutes.Base));

        var report = await f.GetAsync<IncidentFinalReportView>(IncidentFinalReportRoutes.Report(card.ReportId));
        Assert.Equal(IncidentFinalReportRules.InstitutionalContext, report.InstitutionalContext);
        Assert.Equal(nameof(UserRole.ComunidadTestigo), report.ReportedByUsername);
        Assert.Equal(closedAt, report.IncidentClosedAtUtc);
        var person = Assert.Single(report.InvolvedPersons);
        Assert.Equal(MedicalSamples.Input().PatientName, person.PatientName);

        // Sin bloqueo de 24 horas: se edita días después.
        f.Clock.Now = closedAt.AddDays(3);
        await f.SignInAsync(UserRole.Mantenimiento);
        var saved = await f.PutAsync<IncidentFinalReportView>(IncidentFinalReportRoutes.Report(card.ReportId),
            new { description = " Caída en escalera ", consequences = "Esguince", cause = "Piso mojado",
                actionsTaken = "Señalización", incidentType = "Incendio", reportedByUsername = "otro" });
        Assert.Equal("Caída en escalera", saved.Description);
        Assert.Equal(IncidentType.PrimerosAuxilios, saved.IncidentType);
        Assert.Equal(nameof(UserRole.ComunidadTestigo), saved.ReportedByUsername);
        Assert.Equal(nameof(UserRole.Mantenimiento), saved.UpdatedByUsername);
        Assert.True(Assert.Single(await f.GetAsync<IncidentFinalReportCard[]>(IncidentFinalReportRoutes.Base)).HasManualContent);
        Assert.Equal(HttpStatusCode.BadRequest, (await f.Http.PutAsJsonAsync(IncidentFinalReportRoutes.Report(card.ReportId),
            new UpdateIncidentFinalReportRequest(new string('x', 4001), null, null, null), DianaIdentityHost.Json)).StatusCode);
    }

    [Fact]
    public async Task CatalogRequestsRejectMissingExpiredLoggedOutAndDeactivatedRealSessions()
    {
        await using var f = await DianaIdentityHost.StartAsync();
        const string route = "api/v1/locations/modules";
        f.Http.DefaultRequestHeaders.Add("X-Dev-Role", "SySO");
        f.Http.DefaultRequestHeaders.Add("X-Dev-User-Id", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Http.GetAsync(route)).StatusCode);
        await f.SignInAsync(UserRole.SySO);
        Assert.Equal(HttpStatusCode.OK, (await f.Http.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.PostAsync("api/v1/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Http.GetAsync(route)).StatusCode);
        await f.SignInAsync(UserRole.SySO);
        f.Clock.Now += TimeSpan.FromHours(8);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Http.GetAsync(route)).StatusCode);
        await f.SignInAsync(UserRole.Mantenimiento);
        var token = f.Http.DefaultRequestHeaders.Authorization;
        await f.SignInAsync(UserRole.SySO);
        await f.MarkInactiveAsync(UserRole.Mantenimiento);
        Assert.Equal(HttpStatusCode.NoContent,
            (await f.Http.DeleteAsync($"api/v1/users/{f.Users[UserRole.Mantenimiento]}")).StatusCode);
        f.Http.DefaultRequestHeaders.Authorization = token;
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Http.GetAsync(route)).StatusCode);
    }

    [SqlServerFact]
    public async Task MigratedSqlServerConnectsRealAccountsBrigadesAndPhysicianRecords()
    {
        await using var f = await DianaIdentityHost.StartAsync(sqlServer: true);
        await VerifyBrigadesAsync(f);
        await VerifyInjuriesAsync(f);
        await VerifyFinalReportAsync(f);
    }
}

internal sealed class DianaIdentityHost : IAsyncDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    internal const string Password = "clave-exclusiva-de-pruebas";
    private readonly SqliteConnection? connection;
    private readonly string? temporaryDatabase;
    internal WebApplication App { get; }
    internal HttpClient Http { get; }
    internal BrigadeClock Clock { get; }
    internal Dictionary<UserRole, Guid> Users { get; } = [];
    private DianaIdentityHost(WebApplication app, SqliteConnection? connection, BrigadeClock clock, string? temporaryDatabase) {
        App = app; this.connection = connection; Clock = clock; this.temporaryDatabase = temporaryDatabase;
        Http = new HttpClient(new IdentityPipelineHandler(((IApplicationBuilder)app).Build(), app.Services)) { BaseAddress = new Uri("http://in-process/") };
    }
    internal static async Task<DianaIdentityHost> StartAsync(bool sqlServer = false) {
        SqliteConnection? connection = null;
        string? temporaryDatabase = null;
        string? sqlConnection = null;
        if (sqlServer) {
            temporaryDatabase = "DianaIdentityTest_" + Guid.NewGuid().ToString("N");
            sqlConnection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.EnvironmentVariable))
                { InitialCatalog = temporaryDatabase }.ConnectionString;
        } else {
            connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        }
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(LocationsController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddDbContext<AppDbContext>(o => {
            if (sqlServer) o.UseSqlServer(sqlConnection);
            else o.UseSqlite(connection!).ReplaceService<IModelCustomizer, BrigadeSqliteModelCustomizer>();
        });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IIdentityContext, DatabaseIdentityContext>();
        builder.Services.AddScoped<SessionService>();
        builder.Services.AddScoped<IAuditTrail, EfAuditTrail>();
        builder.Services.AddScoped<IBrigadeUserDirectory, BrigadeUserDirectory>();
        builder.Services.AddScoped<IIncidentReader, EfIncidentReader>();
        builder.Services.AddDianaModules();
        builder.Services.AddScoped<IncidentFinalReportService>();
        builder.Services.AddScoped<AccountRegistrationService>();
        builder.Services.AddSingleton<IVerificationEmailSender, LoggingVerificationEmailSender>();
        builder.Services.AddSingleton(Options.Create(new RegistrationSettings { InstitutionalEmailDomains = ["example.test"] }));
        var clock = new BrigadeClock(); builder.Services.AddSingleton<IServerClock>(clock);
        foreach (var (value, i) in new[] { "Primeros auxilios", "Evacuación", "Extinción de fuegos" }.Select((v, i) => (v, i)))
            builder.Configuration[$"Diana:BrigadeSpecialties:{i}"] = value;
        builder.Configuration["Registration:InstitutionalEmailDomains:0"] = "example.test";
        var app = builder.Build(); app.UseRouting();
#pragma warning disable ASP0014 // Transporte MVC en memoria sin sockets.
        app.UseEndpoints(e => e.MapControllers());
#pragma warning restore ASP0014
        var host = new DianaIdentityHost(app, connection, clock, temporaryDatabase);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (sqlServer) await db.Database.MigrateAsync();
        else await db.Database.EnsureCreatedAsync();
        foreach (var role in Enum.GetValues<UserRole>()) {
            var username = role.ToString(); var id = Guid.NewGuid(); host.Users[role] = id;
            var user = new UserAccount { UserId = id, Username = username, NormalizedUsername = username.ToUpperInvariant(),
                Email = username + "@example.test", NormalizedEmail = (username + "@example.test").ToUpperInvariant(),
                FullName = "Ensayo " + role, Role = role, CreatedAtUtc = clock.UtcNow, UpdatedAtUtc = clock.UtcNow };
            PasswordCredentials.Set(user, Password); db.Users.Add(user);
        }
        await db.SaveChangesAsync(); return host;
    }
    internal async Task<(ModuleLocation Module, FloorLocation Floor, Guid Brigade)> StructureAsync(string code, string name, string? email = null, string floorName = "Piso 1")
    {
        var admin = Http.DefaultRequestHeaders.Authorization;
        email ??= (await AddUserAsync("lider." + code, UserRole.LiderBrigada)).Email;
        Assert.Equal(HttpStatusCode.NoContent,(await Http.PutAsJsonAsync("api/v1/structure/authorizations/" + code, new LeaderEmail(email))).StatusCode);
        await SignInAsync(email);
        using var response = await Http.PostAsJsonAsync("api/v1/structure/mine", new StructureInput(name, "Brigada " + code, [floorName]));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var mine = await GetAsync<JsonElement>("api/v1/structure/mine");
        Http.DefaultRequestHeaders.Authorization = admin;
        return (mine.GetProperty("module").Deserialize<ModuleLocation>(Json)!, mine.GetProperty("floors")[0].Deserialize<FloorLocation>(Json)!,
            mine.GetProperty("brigade").GetProperty("brigadeId").GetGuid());
    }
    internal Task SignInAsync(UserRole role) => SignInAsync(role + "@example.test");
    internal async Task SignInAsync(string email) {
        var login = await PostAsync<LoginResponse>("api/v1/auth/login", new LoginRequest(email, Password));
        Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
    }
    internal async Task<UserAccount> AddUserAsync(string username, UserRole role) {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = new UserAccount { UserId = Guid.NewGuid(), Username = username, NormalizedUsername = username.ToUpperInvariant(),
            Email = username + "@example.test", NormalizedEmail = (username + "@example.test").ToUpperInvariant(),
            FullName = username, Role = role, CreatedAtUtc = Clock.UtcNow, UpdatedAtUtc = Clock.UtcNow, EmailVerifiedAtUtc = Clock.UtcNow };
        PasswordCredentials.Set(user, Password); db.Users.Add(user); await db.SaveChangesAsync();
        return user;
    }
    internal async Task MarkInactiveAsync(UserRole role) {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(x => x.UserId == Users[role]);
        user.IsActive = false; user.DeactivatedAtUtc = Clock.UtcNow; await db.SaveChangesAsync();
    }
    internal async Task<T> PutAsync<T>(string route, object input) {
        using var response = await Http.PutAsJsonAsync(route, input, Json); return await ReadAsync<T>(response);
    }
    internal async Task<T> PostAsync<T>(string route, object input) {
        using var response = await Http.PostAsJsonAsync(route, input, Json); return await ReadAsync<T>(response);
    }
    internal async Task<T> GetAsync<T>(string route) {
        using var response = await Http.GetAsync(route); return await ReadAsync<T>(response);
    }
    internal async Task<T> ReadAsync<T>(HttpResponseMessage response) {
        Assert.True(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }
    public async ValueTask DisposeAsync() {
        Http.Dispose();
        try {
            if (temporaryDatabase?.StartsWith("DianaIdentityTest_", StringComparison.Ordinal) == true) {
                await using var scope = App.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
            }
        } finally { await App.DisposeAsync(); if (connection is not null) await connection.DisposeAsync(); }
    }
}

internal sealed class IdentityPipelineHandler(RequestDelegate pipeline, IServiceProvider services) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
        await using var scope = services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = ct };
        context.Request.Method = request.Method.Method; context.Request.Scheme = "http";
        context.Request.Host = new HostString("in-process"); context.Request.Protocol = "HTTP/1.1";
        context.Request.Path = request.RequestUri!.AbsolutePath; context.Request.QueryString = new QueryString(request.RequestUri.Query);
        foreach (var header in request.Headers) context.Request.Headers[header.Key] = header.Value.ToArray();
        if (request.Content is not null) {
            var body = await request.Content.ReadAsByteArrayAsync(ct); context.Request.Body = new MemoryStream(body);
            context.Request.ContentLength = body.Length; context.Request.ContentType = request.Content.Headers.ContentType?.ToString();
        }
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = context;
        try {
            using var output = new MemoryStream(); context.Response.Body = output; await pipeline(context);
            var response = new HttpResponseMessage((HttpStatusCode)context.Response.StatusCode) { Content = new ByteArrayContent(output.ToArray()) };
            if (context.Response.ContentType is not null) response.Content.Headers.TryAddWithoutValidation("Content-Type", context.Response.ContentType);
            return response;
        } finally { accessor.HttpContext = null; }
    }
}

public sealed class BrigadeSqliteModelCustomizer(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
{
    public override void Customize(ModelBuilder builder, DbContext context) {
        base.Customize(builder, context);
        foreach (var property in builder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
            if ((Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) == typeof(DateTimeOffset))
                property.SetValueConverter(new DateTimeOffsetToBinaryConverter());
    }
}
