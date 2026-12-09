using System.Security.Claims;
using HandoverLog.Domain;
using HandoverLog.Handovers;

namespace HandoverLog.Auth;

public static class CurrentUser
{
    public static int Id(this ClaimsPrincipal principal) =>
        int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

    public static UserRole Role(this ClaimsPrincipal principal) =>
        Enum.TryParse<UserRole>(principal.FindFirstValue(ClaimTypes.Role), out var role) ? role : UserRole.Employee;

    public static bool IsAdmin(this ClaimsPrincipal principal) => principal.IsInRole(nameof(UserRole.Admin));

    /// <summary>Supervisors and administrators.</summary>
    public static bool IsSupervisor(this ClaimsPrincipal principal) =>
        principal.IsInRole(nameof(UserRole.Supervisor)) || principal.IsInRole(nameof(UserRole.Admin));

    public static Actor Actor(this ClaimsPrincipal principal) =>
        new(principal.Id(), principal.Role(), principal.Identity?.Name ?? "");
}
