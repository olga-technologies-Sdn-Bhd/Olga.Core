using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Olga.Core.Application;
using Olga.Core.Domain;
using Olga.Core.Infrastructure;

namespace Olga.Core.Tests;

public sealed class AdminContextServiceTests
{
    [Fact]
    public async Task Community_admin_is_limited_to_active_unexpired_assignments()
    {
        await using var db = Database();
        SeedPrincipal(db);
        db.Communities.AddRange(
            new Community { CommunityId = "olga", Name = "OLGA" },
            new Community { CommunityId = "other", Name = "Other" },
            new Community { CommunityId = "expired", Name = "Expired" });
        db.AdminCommunityAccessRows.AddRange(
            new AdminCommunityAccess { AdminPrincipalId = "adm_1", CommunityId = "olga", RoleCode = "Olga.CommunityAdmin", GrantedAt = DateTimeOffset.UtcNow.AddDays(-1) },
            new AdminCommunityAccess { AdminPrincipalId = "adm_1", CommunityId = "other", RoleCode = "Olga.CommunityAdmin", Status = "REVOKED", RevokedAt = DateTimeOffset.UtcNow, GrantedAt = DateTimeOffset.UtcNow.AddDays(-1) },
            new AdminCommunityAccess { AdminPrincipalId = "adm_1", CommunityId = "expired", RoleCode = "Olga.CommunityAdmin", GrantedAt = DateTimeOffset.UtcNow.AddDays(-2), ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync();
        var service = new AdminContextService(db);

        var context = await service.ResolveAsync(User("Olga.CommunityAdmin"), default);
        var denied = await Assert.ThrowsAsync<DomainException>(() => service.RequireCommunityAsync(User("Olga.CommunityAdmin"), "other", default));

        Assert.Equal("olga", Assert.Single(context.Communities).CommunityId);
        Assert.Equal(404, denied.StatusCode);
    }

    [Fact]
    public async Task Platform_admin_can_select_every_active_community()
    {
        await using var db = Database();
        SeedPrincipal(db);
        db.Communities.AddRange(
            new Community { CommunityId = "olga", Name = "OLGA" },
            new Community { CommunityId = "other", Name = "Other" },
            new Community { CommunityId = "closed", Name = "Closed", Status = "CLOSED" });
        await db.SaveChangesAsync();

        var context = await new AdminContextService(db).ResolveAsync(User("Olga.PlatformAdmin"), default);

        Assert.True(context.IsPlatformAdmin);
        Assert.Equal(["olga", "other"], context.Communities.Select(value => value.CommunityId).Order().ToArray());
        Assert.Contains("SCI_ADMIN", context.Permissions);
    }

    [Fact]
    public async Task Event_staff_are_limited_to_the_event_permission_and_access_window()
    {
        await using var db = Database();
        SeedPrincipal(db);
        db.Communities.Add(new Community { CommunityId = "olga", Name = "OLGA" });
        db.EventRecords.AddRange(
            new EventRecord { EventId = "assigned", CommunityId = "olga" },
            new EventRecord { EventId = "unassigned", CommunityId = "olga" });
        var now = DateTimeOffset.UtcNow;
        db.Set<AdminEventAccess>().AddRange(
            new AdminEventAccess { AdminPrincipalId = "adm_1", EventId = "assigned", PermissionCode = AdminContextService.EventReportRead, GrantedAt = now.AddHours(-2), ExpiresAt = now.AddHours(2) },
            new AdminEventAccess { AdminPrincipalId = "adm_1", EventId = "assigned", PermissionCode = AdminContextService.EventCheckIn, GrantedAt = now.AddHours(-2), ExpiresAt = now.AddHours(-1) });
        await db.SaveChangesAsync();
        var service = new AdminContextService(db);
        var staff = User(AdminContextService.EventStaffRole);

        Assert.Equal(new EventStaffContext("adm_1", "olga"),
            service.RequireEventStaff(staff, "assigned", AdminContextService.EventReportRead, default));
        Assert.Equal(404, Assert.Throws<DomainException>(() =>
            service.RequireEventStaff(staff, "assigned", AdminContextService.EventCheckIn, default)).StatusCode);
        Assert.Equal(404, Assert.Throws<DomainException>(() =>
            service.RequireEventStaff(staff, "unassigned", AdminContextService.EventReportRead, default)).StatusCode);
        var internalAccess = await Assert.ThrowsAsync<DomainException>(() => service.ResolveAsync(staff, default));
        Assert.Equal(403, internalAccess.StatusCode);
    }

    [Fact]
    public async Task Suspended_admin_principal_is_rejected()
    {
        await using var db = Database();
        SeedPrincipal(db, status: "SUSPENDED");
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<DomainException>(() => new AdminContextService(db).ResolveAsync(User("Olga.CommunityAdmin"), default));

        Assert.Equal(("ADMIN_PRINCIPAL_NOT_FOUND", 403), (error.Code, error.StatusCode));
    }

    private static CoreDbContext Database() => new(new DbContextOptionsBuilder<CoreDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static void SeedPrincipal(CoreDbContext db, string status = "ACTIVE") => db.AdminPrincipals.Add(new AdminPrincipal
    {
        AdminPrincipalId = "adm_1",
        ProviderTenantId = "tenant_1",
        ProviderSubjectHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("subject_1"))).ToLowerInvariant(),
        DisplayName = "Admin",
        Status = status
    });

    private static ClaimsPrincipal User(string role) => new(new ClaimsIdentity([
        new Claim("tid", "tenant_1"), new Claim("oid", "subject_1"), new Claim("roles", role)
    ], "test"));
}
