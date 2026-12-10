using System.Security.Claims;
using System.Security.Cryptography;
using AcademicSentinel.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace AcademicSentinel.Server.Services;

public sealed class NeonSessionValidator(AppDbContext db, INeonAuthService neon, IDataProtectionProvider protection, IConfiguration config)
{
    public async Task<bool> ValidateAsync(ClaimsPrincipal principal)
    {
        if (!int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return false;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == id);
        if (user is null) return false;
        if (user.NeonAuthId is null) return principal.FindFirstValue("neon_subject") is null
            && (!neon.Enabled || new TestAccountPolicy(config).Allows(user.Email));
        if (!neon.Enabled || !user.IsLoggedIn || principal.FindFirstValue("neon_subject") != user.NeonAuthId) return false;
        var encrypted = principal.FindFirstValue("neon_session");
        if (encrypted is null) return false;
        string cookie;
        try { cookie = protection.CreateProtector("AcademicSentinel.NeonSession.v1").Unprotect(encrypted); }
        catch (CryptographicException) { return false; }
        // Do not cache: a Neon password reset or revoked session must invalidate
        // the application JWT on its next request, including new hub connections.
        var session = await neon.GetSessionAsync(cookie);
        return session.Success && session.Verified && session.Subject == user.NeonAuthId;
    }
}
