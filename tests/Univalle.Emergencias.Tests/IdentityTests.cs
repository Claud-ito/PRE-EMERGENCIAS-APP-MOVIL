using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Univalle.Emergencias.Api.Data;
using Univalle.Emergencias.Api.Diana;
using Univalle.Emergencias.Api.Identity;
using Univalle.Emergencias.Api.Services;
using Univalle.Emergencias.Contracts.Common;
using Univalle.Emergencias.Contracts.Identity;
using Xunit;

namespace Univalle.Emergencias.Tests;

public sealed class IdentityTests
{
    private const string Password = "clave-de-prueba-segura";

    [Fact]
    public void PasswordsUseDistinctSaltsAndRejectWrongValues()
    {
        var first = new UserAccount();
        var second = new UserAccount();
        PasswordCredentials.Set(first, Password);
        PasswordCredentials.Set(second, Password);

        Assert.NotEqual(first.PasswordSalt, second.PasswordSalt);
        Assert.NotEqual(first.PasswordHash, second.PasswordHash);
        Assert.True(PasswordCredentials.Verify(first, Password));
        Assert.False(PasswordCredentials.Verify(first, "otra-clave-de-prueba"));
    }

    [Fact]
    public async Task LoginUsesEmailInactiveAccountsKeepAccessAndSessionsExpire()
    {
        await using var connection = await OpenAsync();
        var provider = new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero));
        var clock = new SystemServerClock(provider);
        await using var db = NewDb(connection);
        var user = CreateUser(clock, "testigo", UserRole.ComunidadTestigo);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var sessions = new SessionService(db, clock, new EfAuditTrail(db, clock));

        Assert.Null(await sessions.LoginAsync(new LoginRequest("testigo@example.test", "incorrecta")));
        // RF01 V5: el ingreso es por correo, no por nombre de usuario.
        Assert.Null(await sessions.LoginAsync(new LoginRequest("testigo", Password)));
        var login = await sessions.LoginAsync(new LoginRequest(" TESTIGO@example.test ", Password));
        Assert.NotNull(login);
        Assert.Equal("testigo", login.User.Username);
        Assert.Equal(provider.GetUtcNow().AddHours(8), login.ExpiresAtUtc);
        Assert.NotEqual(db.UserSessions.Single().TokenHash, login.AccessToken);

        var identity = Identity(db, clock, login.AccessToken);
        Assert.Equal(user.UserId, (await identity.GetCurrentAsync())?.UserId);

        // RF03 V5: Inactiva es un estado personal y no bloquea el acceso.
        user.IsActive = false;
        await db.SaveChangesAsync();
        Assert.NotNull(await identity.GetCurrentAsync());
        Assert.NotNull(await sessions.LoginAsync(new LoginRequest("testigo@example.test", Password)));

        provider.Advance(TimeSpan.FromHours(8));
        Assert.Null(await identity.GetCurrentAsync());
    }

    [Fact]
    public void ManagerAndPhysicianPermissionsStaySeparate()
    {
        Assert.Equal(6, Enum.GetValues<UserRole>().Length);
        foreach (var role in Enum.GetValues<UserRole>())
        {
            Assert.Contains("suggestions.read", RolePermissions.For(role));
            Assert.Contains("suggestions.write", RolePermissions.For(role));
        }
        foreach (var manager in new[] { UserRole.SySO, UserRole.Mantenimiento })
        {
            Assert.Contains(PermissionCodes.ManageUsers, RolePermissions.For(manager));
            Assert.Contains(PermissionCodes.ReadInjurySummary, RolePermissions.For(manager));
            Assert.Contains(PermissionCodes.ManageIncidentReports, RolePermissions.For(manager));
            Assert.DoesNotContain(PermissionCodes.RecordInjury, RolePermissions.For(manager));
        }
        Assert.Contains(PermissionCodes.RecordInjury, RolePermissions.For(UserRole.Medico));
        Assert.DoesNotContain(PermissionCodes.ManageUsers, RolePermissions.For(UserRole.Medico));
        Assert.DoesNotContain(PermissionCodes.ReadInjurySummary, RolePermissions.For(UserRole.Medico));
        Assert.DoesNotContain(PermissionCodes.ManageIncidentReports, RolePermissions.For(UserRole.Brigadista));
    }

    [Fact]
    public async Task CommunityRegistersWithoutACodeButNotWithAnAdministrativeEmail()
    {
        await using var connection = await OpenAsync();
        var clock = new SystemServerClock(new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero)));
        await using var db = NewDb(connection);
        var sender = new RecordingEmailSender();
        var registration = Registration(db, clock, sender);

        // Comunidad se registra con cualquier correo y entra de inmediato, sin código.
        var request = new RegisterAccountRequest("persona@gmail.com", "persona.uno", Password, AccountKind.Comunidad);
        var completed = Assert.IsType<RegistrationResult.Completed>(await registration.StartAsync(request));
        Assert.Empty(sender.Codes);
        Assert.Equal(UserRole.ComunidadTestigo, completed.Value.User.Role);
        var user = await db.Users.SingleAsync();
        Assert.Null(user.EmailVerifiedAtUtc);
        Assert.Equal(user.UserId, (await Identity(db, clock, completed.Value.AccessToken).GetCurrentAsync())?.UserId);
        Assert.Equal(AccountErrorCodes.EmailAlreadyRegistered,
            Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(request)).Code);
        Assert.Equal(AccountErrorCodes.UsernameTaken, Assert.IsType<RegistrationResult.Failed>(
            await registration.StartAsync(request with { Email = "otra@gmail.com" })).Code);

        // Un correo de la lista autorizada solo abre una cuenta Administrativa.
        await Authorize(db, clock, "brigadista@univalle.edu", UserRole.Brigadista);
        var reserved = Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(
            new RegisterAccountRequest("Brigadista@univalle.edu", "brigadista", Password, AccountKind.Comunidad)));
        Assert.Equal(AccountErrorCodes.EmailReservedForAdministrative, reserved.Code);
        Assert.Equal(AccountErrorCodes.RoleNotAuthorized, Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(
            new RegisterAccountRequest("x@gmail.com", "x.uno", Password, AccountKind.Comunidad, UserRole.Medico))).Code);
        Assert.Single(await db.Users.ToListAsync());
    }

    [Fact]
    public async Task AdministrativeCodeIsInstitutionalSingleUseAndRateLimited()
    {
        await using var connection = await OpenAsync();
        var provider = new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero));
        var clock = new SystemServerClock(provider);
        await using var db = NewDb(connection);
        var sender = new RecordingEmailSender();
        var registration = Registration(db, clock, sender);
        await Authorize(db, clock, "persona@gmail.com", UserRole.Brigadista);
        await Authorize(db, clock, "persona@univalle.edu", UserRole.Brigadista);

        var notInstitutional = Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(
            new RegisterAccountRequest("persona@gmail.com", "persona.uno", Password, AccountKind.Administrativo, UserRole.Brigadista)));
        Assert.Equal(AccountErrorCodes.EmailNotInstitutional, notInstitutional.Code);
        Assert.Contains("@univalle.edu", notInstitutional.Title);

        var request = new RegisterAccountRequest("persona@univalle.edu", "persona.uno", Password, AccountKind.Administrativo, UserRole.Brigadista);
        var pending = Assert.IsType<RegistrationResult.Pending>(await registration.StartAsync(request));
        Assert.Equal(provider.GetUtcNow().AddMinutes(10), pending.Value.CodeExpiresAtUtc);
        Assert.Equal(provider.GetUtcNow().AddMinutes(1), pending.Value.ResendAvailableAtUtc);
        Assert.Empty(await db.Users.ToListAsync());
        var code = Assert.Single(sender.Codes);
        Assert.Matches("^[0-9]{6}$", code);
        Assert.DoesNotContain(code, (await db.PendingRegistrations.SingleAsync()).CodeHash);

        // El reenvío respeta el minuto de espera también en la API.
        provider.Advance(TimeSpan.FromSeconds(20));
        var tooSoon = Assert.IsType<RegistrationResult.Failed>(
            await registration.ResendAsync(new ResendRegistrationCodeRequest("persona@univalle.edu")));
        Assert.Equal(AccountErrorCodes.ResendTooSoon, tooSoon.Code);
        Assert.Equal(pending.Value.ResendAvailableAtUtc, tooSoon.ResendAvailableAtUtc);
        Assert.Contains("40 segundos", tooSoon.Title);
        Assert.Equal(AccountErrorCodes.ResendTooSoon,
            Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(request)).Code);

        var wrong = code == "000000" ? "000001" : "000000";
        var rejected = Assert.IsType<RegistrationResult.Failed>(
            await registration.VerifyAsync(new VerifyRegistrationRequest("persona@univalle.edu", wrong)));
        Assert.Equal(AccountErrorCodes.InvalidCode, rejected.Code);
        Assert.Contains("4 intentos", rejected.Title);

        var completed = Assert.IsType<RegistrationResult.Completed>(
            await registration.VerifyAsync(new VerifyRegistrationRequest("PERSONA@univalle.edu", code)));
        Assert.Equal(UserRole.Brigadista, completed.Value.User.Role);
        var user = await db.Users.SingleAsync();
        Assert.NotNull(user.EmailVerifiedAtUtc);
        Assert.Equal("persona.uno", user.FullName);

        // El código es de un solo uso.
        var reused = Assert.IsType<RegistrationResult.Failed>(
            await registration.VerifyAsync(new VerifyRegistrationRequest("persona@univalle.edu", code)));
        Assert.Equal(AccountErrorCodes.RegistrationNotFound, reused.Code);
        Assert.Equal(409, Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(request)).Status);
    }

    [Fact]
    public async Task VerificationCodesExpireAndLockAfterTooManyAttempts()
    {
        await using var connection = await OpenAsync();
        var provider = new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero));
        var clock = new SystemServerClock(provider);
        await using var db = NewDb(connection);
        var sender = new RecordingEmailSender();
        var registration = Registration(db, clock, sender);
        await Authorize(db, clock, "expira@univalle.edu", UserRole.Medico);
        var request = new RegisterAccountRequest("expira@univalle.edu", "expira", Password, AccountKind.Administrativo, UserRole.Medico);
        Assert.IsType<RegistrationResult.Pending>(await registration.StartAsync(request));

        provider.Advance(TimeSpan.FromMinutes(10));
        var expired = Assert.IsType<RegistrationResult.Failed>(
            await registration.VerifyAsync(new VerifyRegistrationRequest("expira@univalle.edu", sender.Codes[^1])));
        Assert.Equal(AccountErrorCodes.CodeExpired, expired.Code);

        Assert.IsType<RegistrationResult.Pending>(
            await registration.ResendAsync(new ResendRegistrationCodeRequest("expira@univalle.edu")));
        var fresh = sender.Codes[^1];
        var wrong = fresh == "111111" ? "222222" : "111111";
        RegistrationResult.Failed? last = null;
        for (var i = 0; i < 5; i++)
            last = Assert.IsType<RegistrationResult.Failed>(
                await registration.VerifyAsync(new VerifyRegistrationRequest("expira@univalle.edu", wrong)));
        Assert.Equal(AccountErrorCodes.CodeAttemptsExhausted, last!.Code);
        Assert.Empty(await db.PendingRegistrations.ToListAsync());
        Assert.IsType<RegistrationResult.Failed>(
            await registration.VerifyAsync(new VerifyRegistrationRequest("expira@univalle.edu", fresh)));
        Assert.Empty(await db.Users.ToListAsync());
    }

    [Fact]
    public async Task UnavailableSenderDoesNotLeaveARegistration()
    {
        await using var connection = await OpenAsync();
        var clock = new SystemServerClock(new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero)));
        await using var db = NewDb(connection);
        await Authorize(db, clock, "persona@univalle.edu", UserRole.Brigadista);
        var registration = Registration(db, clock, new RecordingEmailSender { Fail = true });
        var result = Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(
            new RegisterAccountRequest("persona@univalle.edu", "persona", Password, AccountKind.Administrativo, UserRole.Brigadista)));
        Assert.Equal(503, result.Status);
        Assert.Equal(AccountErrorCodes.EmailSenderUnavailable, result.Code);
        Assert.Empty(await db.PendingRegistrations.ToListAsync());
    }

    private static async Task Authorize(AppDbContext db, IServerClock clock, string email, params UserRole[] roles)
    {
        var row = new AuthorizedEmail
        {
            AuthorizedEmailId = Guid.NewGuid(), Email = email, NormalizedEmail = email.ToUpperInvariant(),
            CreatedAtUtc = clock.UtcNow, UpdatedAtUtc = clock.UtcNow
        };
        row.SetRoles(roles);
        db.AuthorizedEmails.Add(row);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AdministrativeRegistrationRequiresAnAuthorizedEmailAndRole()
    {
        await using var connection = await OpenAsync();
        var clock = new SystemServerClock(new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero)));
        await using var db = NewDb(connection);
        var manager = CreateUser(clock, "siso", UserRole.SySO);
        db.Users.Add(manager);
        await db.SaveChangesAsync();
        var sender = new RecordingEmailSender();
        var registration = Registration(db, clock, sender);
        var request = new RegisterAccountRequest(
            "medico@univalle.edu", "medico.uno", Password, AccountKind.Administrativo, UserRole.Medico);

        var notListed = Assert.IsType<RegistrationResult.Failed>(await registration.StartAsync(request));
        Assert.Equal(AccountErrorCodes.EmailNotAuthorized, notListed.Code);

        var emails = AuthorizedEmails(db, clock, manager);
        Assert.IsType<ObjectResult>(await emails.Create(
            new AuthorizedEmailInput("medico@gmail.com", [UserRole.Medico]), default));
        Assert.IsType<ObjectResult>(await emails.Create(
            new AuthorizedEmailInput("medico@univalle.edu", [UserRole.ComunidadTestigo]), default));
        Assert.IsType<CreatedAtActionResult>(await emails.Create(
            new AuthorizedEmailInput("medico@univalle.edu", [UserRole.Medico]), default));

        var wrongRole = Assert.IsType<RegistrationResult.Failed>(
            await registration.StartAsync(request with { Role = UserRole.SySO }));
        Assert.Equal(AccountErrorCodes.RoleNotAuthorized, wrongRole.Code);
        Assert.IsType<RegistrationResult.Pending>(await registration.StartAsync(request));
        var completed = Assert.IsType<RegistrationResult.Completed>(await registration.VerifyAsync(
            new VerifyRegistrationRequest("medico@univalle.edu", sender.Codes[^1])));
        Assert.Equal(UserRole.Medico, completed.Value.User.Role);
    }

    [Fact]
    public async Task VerifiedReplacementFromOfficialRegisterInheritsOriginalStructure()
    {
        await using var connection = await OpenAsync();
        var clock = new BrigadeClock();
        await using var db = NewDb(connection);
        var manager = CreateUser(clock, "siso", UserRole.SySO);
        db.Add(manager);
        await db.SaveChangesAsync();
        var admin = AuthorizedEmails(db, clock, manager);
        var sender = new RecordingEmailSender();
        var registration = Registration(db, clock, sender);
        async Task<UserAccount> Verify(string username)
        {
            var email = username + "@univalle.edu";
            var request = new RegisterAccountRequest(email, username, Password, AccountKind.Administrativo, UserRole.LiderBrigada);
            Assert.IsType<RegistrationResult.Pending>(await registration.StartAsync(request));
            Assert.IsType<RegistrationResult.Completed>(await registration.VerifyAsync(new(email, sender.Codes[^1])));
            return await db.Users.SingleAsync(x => x.Email == email);
        }
        var input = new AuthorizedEmailInput("primero@univalle.edu", [UserRole.LiderBrigada]);
        Assert.IsType<CreatedAtActionResult>(await admin.Create(input, default));
        var first = await Verify("primero");
        var structure = new ModuleStructureController(db, new EfAuditTrail(db, clock),
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), clock);
        Attach(structure, first);
        Assert.IsType<NoContentResult>(await structure.Initialize(new("Bloque A", "Brigada A", ["PB"], "A"), default));
        var team = await db.Set<Brigade>().SingleAsync();
        var row = await db.AuthorizedEmails.SingleAsync();
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.IsType<OkObjectResult>(await admin.Update(row.AuthorizedEmailId,
            input with { Email = "sustituto@univalle.edu", ModuleId = team.ModuleId, BrigadeId = team.BrigadeId }, default));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await structure.Mine(default)).StatusCode);
        var successor = await Verify("sustituto");
        Attach(structure, successor);
        Assert.IsType<OkObjectResult>(await structure.Mine(default));
        var actual = await new BrigadeLeaderLookup(db).GetCurrentLeaderAsync(team.ModuleId, clock.Now);
        Assert.Equal(successor.UserId, actual!.UserId);
        Assert.Equal(team.BrigadeId, actual.BrigadeId);
        Assert.Equal(successor.UserId, (await db.Set<BrigadeModuleAssignment>().SingleAsync(x => x.EndedAtUtc == null)).LeaderUserId);
    }

    [Fact]
    public async Task OwnersMarkTheirStatusAndManagersDeleteOnlyInactiveAccounts()
    {
        await using var connection = await OpenAsync();
        var clock = new SystemServerClock(new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 11, 0, 0, TimeSpan.Zero)));
        await using var db = NewDb(connection);
        var manager = CreateUser(clock, "siso", UserRole.SySO);
        var leader = CreateUser(clock, "lider", UserRole.LiderBrigada);
        var witness = CreateUser(clock, "testigo", UserRole.ComunidadTestigo);
        db.Users.AddRange(manager, leader, witness);
        var module = new LocationModule { ModuleId = Guid.NewGuid(), Code = "A", Name = "Módulo A" };
        db.Add(module);
        var brigade = new Brigade { BrigadeId = Guid.NewGuid(), ModuleId = module.ModuleId, Name = "Brigada de ensayo", LeaderUserId = leader.UserId };
        db.Add(brigade);
        var authorization = new AuthorizedEmail
        {
            AuthorizedEmailId = Guid.NewGuid(), Email = leader.Email, NormalizedEmail = leader.NormalizedEmail,
            BrigadeId = brigade.BrigadeId, CreatedAtUtc = clock.UtcNow, UpdatedAtUtc = clock.UtcNow
        };
        authorization.SetRoles([UserRole.LiderBrigada]);
        db.AuthorizedEmails.Add(authorization);
        await db.SaveChangesAsync();
        var sessions = new SessionService(db, clock, new EfAuditTrail(db, clock));
        var leaderLogin = (await sessions.LoginAsync(new LoginRequest(leader.Email, Password)))!;

        var users = new UsersController(db, clock, new EfAuditTrail(db, clock));
        Attach(users, manager);
        var all = Listed(await users.List());
        Assert.Equal(3, all.Count);
        Assert.Single(Listed(await users.List(role: UserRole.LiderBrigada)));
        Assert.Single(Listed(await users.List(email: "TESTIGO@")));

        // Una cuenta Activa no se puede eliminar.
        var active = Assert.IsType<ObjectResult>(await users.Delete(leader.UserId, default));
        Assert.Equal(409, active.StatusCode);

        // El titular marca su cuenta como Inactiva sin perder el acceso.
        var auth = new AuthController(db, sessions, null!, clock, new EfAuditTrail(db, clock));
        Attach(auth, leader);
        Assert.IsType<OkObjectResult>(await auth.UpdateMyStatus(new UpdateMyStatusRequest(false), default));
        Assert.False((await db.Users.SingleAsync(x => x.UserId == leader.UserId)).IsActive);
        Assert.NotNull(await Identity(db, clock, leaderLogin.AccessToken).GetCurrentAsync());
        Assert.Single(Listed(await users.List(UserStatusFilter.Inactive)));
        Assert.Equal(2, Listed(await users.List(UserStatusFilter.Active)).Count);

        Assert.IsType<NoContentResult>(await users.Delete(leader.UserId, default));
        var deleted = await db.Users.SingleAsync(x => x.UserId == leader.UserId);
        Assert.NotNull(deleted.DeletedAtUtc);
        Assert.Equal("lider", deleted.Username);
        Assert.DoesNotContain(deleted.Email, "lider@example.test");
        Assert.All(await db.UserSessions.Where(x => x.UserId == leader.UserId).ToListAsync(),
            x => Assert.NotNull(x.RevokedAtUtc));
        Assert.Null(await Identity(db, clock, leaderLogin.AccessToken).GetCurrentAsync());
        Assert.Null(await sessions.LoginAsync(new LoginRequest("lider@example.test", Password)));
        Assert.DoesNotContain(Listed(await users.List()), x => x.UserId == leader.UserId);
        Assert.IsType<NotFoundResult>(await users.Delete(leader.UserId, default));
        // El vínculo con la brigada se conserva sin roles para autorizar al sustituto.
        var kept = await db.AuthorizedEmails.SingleAsync();
        Assert.Equal(brigade.BrigadeId, kept.BrigadeId);
        Assert.Empty(kept.GetRoles());
        Assert.Contains(await db.AuditEntries.ToListAsync(), x => x.Action == "user.delete");
    }

    [Fact]
    public async Task RemovingAnAuthorizationReturnsTheAccountToCommunity()
    {
        await using var connection = await OpenAsync();
        var clock = new SystemServerClock(new ManualTimeProvider(new DateTimeOffset(2026, 11, 20, 11, 0, 0, TimeSpan.Zero)));
        await using var db = NewDb(connection);
        var manager = CreateUser(clock, "siso", UserRole.SySO, "siso@univalle.edu");
        var physician = CreateUser(clock, "medico", UserRole.Medico, "medico@univalle.edu");
        db.Users.AddRange(manager, physician);
        await db.SaveChangesAsync();
        var emails = AuthorizedEmails(db, clock, manager);
        var own = Assert.IsType<CreatedAtActionResult>(await emails.Create(
            new AuthorizedEmailInput("siso@univalle.edu", [UserRole.SySO]), default));
        var created = Assert.IsType<CreatedAtActionResult>(await emails.Create(
            new AuthorizedEmailInput("medico@univalle.edu", [UserRole.Medico]), default));
        var view = Assert.IsType<AuthorizedEmailView>(created.Value);
        Assert.Equal(physician.UserId, view.RegisteredUserId);
        var listed = Assert.IsType<OkObjectResult>(await emails.List("medico"));
        Assert.Single(Assert.IsAssignableFrom<IEnumerable<AuthorizedEmailView>>(listed.Value));

        var sessions = new SessionService(db, clock, new EfAuditTrail(db, clock));
        var login = (await sessions.LoginAsync(new LoginRequest(physician.Email, Password)))!;

        // Quitar el rol con el que se registró la cuenta la devuelve a Comunidad y cierra sus sesiones.
        Assert.IsType<OkObjectResult>(await emails.Update(view.AuthorizedEmailId,
            new AuthorizedEmailInput("medico@univalle.edu", [UserRole.Brigadista]), default));
        Assert.Equal(UserRole.ComunidadTestigo, (await db.Users.SingleAsync(x => x.UserId == physician.UserId)).Role);
        Assert.Null(await Identity(db, clock, login.AccessToken).GetCurrentAsync());

        // SySO no puede retirar su propia autorización.
        var ownView = Assert.IsType<AuthorizedEmailView>(own.Value);
        Assert.Equal(409, Assert.IsType<ObjectResult>(await emails.Delete(ownView.AuthorizedEmailId, default)).StatusCode);
        Assert.IsType<NoContentResult>(await emails.Delete(view.AuthorizedEmailId, default));
        Assert.Single(await db.AuthorizedEmails.ToListAsync());
    }

    [Fact]
    public async Task BulkDeleteRemovesOnlyInactiveAccountsOfTheCurrentFilter()
    {
        await using var connection = await OpenAsync();
        var clock = new SystemServerClock(new ManualTimeProvider(new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero)));
        await using var db = NewDb(connection);
        var manager = CreateUser(clock, "siso", UserRole.SySO);
        var activeWitness = CreateUser(clock, "activo", UserRole.ComunidadTestigo);
        var inactiveWitness = CreateUser(clock, "inactivo", UserRole.ComunidadTestigo);
        var inactiveMedic = CreateUser(clock, "medico", UserRole.Medico);
        inactiveWitness.IsActive = inactiveMedic.IsActive = false;
        db.Users.AddRange(manager, activeWitness, inactiveWitness, inactiveMedic);
        await db.SaveChangesAsync();
        var users = new UsersController(db, clock, new EfAuditTrail(db, clock));
        Attach(users, manager);

        var filter = new UserListFilter(Role: UserRole.ComunidadTestigo);
        var preview = Assert.IsType<UserBulkDeletePreview>(
            Assert.IsType<OkObjectResult>(await users.BulkDeletePreview(filter, default)).Value);
        Assert.Equal((2, 1, 1), (preview.Total, preview.Eligible, preview.NotEligible));

        // Si la confirmación no coincide con lo que hay ahora, no se borra nada.
        var changed = Assert.IsType<ObjectResult>(await users.BulkDelete(new UserBulkDeleteRequest(filter, 2), default));
        Assert.Equal(409, changed.StatusCode);
        Assert.Equal(4, Listed(await users.List()).Count);

        var result = Assert.IsType<UserBulkDeleteResult>(Assert.IsType<OkObjectResult>(
            await users.BulkDelete(new UserBulkDeleteRequest(filter, preview.Eligible), default)).Value);
        Assert.Equal((1, 1), (result.Deleted, result.Kept));
        var remaining = Listed(await users.List());
        Assert.DoesNotContain(remaining, x => x.UserId == inactiveWitness.UserId);
        // El médico inactivo queda fuera del filtro de rol y la cuenta activa se conserva.
        Assert.Contains(remaining, x => x.UserId == inactiveMedic.UserId);
        Assert.Contains(remaining, x => x.UserId == activeWitness.UserId);
        Assert.Equal("inactivo", (await db.Users.SingleAsync(x => x.UserId == inactiveWitness.UserId)).Username);
        Assert.Contains(await db.AuditEntries.ToListAsync(), x => x.Action == "user.bulk-delete");
    }

    [Fact]
    public async Task CommunityAccountMustBeDeletedBeforeItsEmailIsAuthorized()
    {
        await using var connection = await OpenAsync();
        var clock = new SystemServerClock(new ManualTimeProvider(new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero)));
        await using var db = NewDb(connection);
        var manager = CreateUser(clock, "siso", UserRole.SySO);
        db.Users.Add(manager);
        await db.SaveChangesAsync();
        var sender = new RecordingEmailSender();
        var registration = Registration(db, clock, sender);
        var community = Assert.IsType<RegistrationResult.Completed>(await registration.StartAsync(
            new RegisterAccountRequest("ana@univalle.edu", "ana", Password, AccountKind.Comunidad)));
        var emails = AuthorizedEmails(db, clock, manager);
        var input = new AuthorizedEmailInput("ana@univalle.edu", [UserRole.Medico]);

        var blocked = Assert.IsType<ObjectResult>(await emails.Create(input, default));
        Assert.Equal(AccountErrorCodes.EmailHasCommunityAccount,
            Assert.IsType<ProblemDetails>(blocked.Value).Extensions["code"]);

        // La persona marca su cuenta Inactiva, SySO la elimina, autoriza el correo y se registra de nuevo.
        var account = await db.Users.SingleAsync(x => x.UserId == community.Value.User.UserId);
        account.IsActive = false;
        await db.SaveChangesAsync();
        var users = new UsersController(db, clock, new EfAuditTrail(db, clock));
        Attach(users, manager);
        Assert.IsType<NoContentResult>(await users.Delete(account.UserId, default));
        Assert.IsType<CreatedAtActionResult>(await emails.Create(input, default));
        Assert.IsType<RegistrationResult.Pending>(await registration.StartAsync(
            new RegisterAccountRequest("ana@univalle.edu", "ana.medico", Password, AccountKind.Administrativo, UserRole.Medico)));
        var admin = Assert.IsType<RegistrationResult.Completed>(await registration.VerifyAsync(new("ana@univalle.edu", sender.Codes[^1])));
        Assert.Equal(UserRole.Medico, admin.Value.User.Role);
        Assert.NotEqual(account.UserId, admin.Value.User.UserId);
    }

    private static List<UserView> Listed(IActionResult result) =>
        Assert.IsAssignableFrom<IEnumerable<UserView>>(Assert.IsType<OkObjectResult>(result).Value).ToList();

    private static AuthorizedEmailsController AuthorizedEmails(AppDbContext db, IServerClock clock, UserAccount actor)
    {
        var controller = new AuthorizedEmailsController(db, clock, new EfAuditTrail(db, clock),
            Options.Create(new RegistrationSettings { InstitutionalEmailDomains = ["univalle.edu", "example.test"] }));
        Attach(controller, actor);
        return controller;
    }

    private static AccountRegistrationService Registration(AppDbContext db, IServerClock clock, IVerificationEmailSender sender)
    {
        var audit = new EfAuditTrail(db, clock);
        return new AccountRegistrationService(db, clock, audit, new SessionService(db, clock, audit), sender,
            Options.Create(new RegistrationSettings { InstitutionalEmailDomains = ["univalle.edu"] }),
            NullLogger<AccountRegistrationService>.Instance);
    }

    private static DatabaseIdentityContext Identity(AppDbContext db, IServerClock clock, string token)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = $"Bearer {token}";
        return new DatabaseIdentityContext(new HttpContextAccessor { HttpContext = http }, db, clock);
    }

    private static void Attach(ControllerBase controller, UserAccount actor)
    {
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.HttpContext.Items[RequirePermissionAttribute.ActorKey] =
            new AuthenticatedUser(actor.UserId, true, actor.Role, RolePermissions.For(actor.Role));
    }

    private static UserAccount CreateUser(IServerClock clock, string name, UserRole role, string? email = null)
    {
        email ??= $"{name}@example.test";
        var user = new UserAccount
        {
            UserId = Guid.NewGuid(),
            Username = name,
            NormalizedUsername = name.ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            FullName = name,
            Role = role,
            CreatedAtUtc = clock.UtcNow,
            UpdatedAtUtc = clock.UtcNow
        };
        PasswordCredentials.Set(user, Password);
        return user;
    }

    private static AppDbContext NewDb(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    private static async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = NewDb(connection);
        await db.Database.EnsureCreatedAsync();
        return connection;
    }

    private sealed class RecordingEmailSender : IVerificationEmailSender
    {
        public List<string> Codes { get; } = [];
        public bool Fail { get; init; }

        public Task SendVerificationCodeAsync(string email, string username, string code,
            DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new VerificationEmailUnavailableException("Sin remitente de ensayo.");
            Codes.Add(code);
            return Task.CompletedTask;
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }
}
