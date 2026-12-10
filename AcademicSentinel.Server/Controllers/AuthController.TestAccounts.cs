using AcademicSentinel.Server.DTOs;
using AcademicSentinel.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AcademicSentinel.Server.Controllers;

public partial class AuthController
{
    private bool IsDummyEmail(string? email) => new TestAccountPolicy(_configuration).Allows(email);

    private async Task<bool> UsesDummyAccountAsync(string? email) => IsDummyEmail(email)
        // An already verified managed identity must never be downgraded to a
        // dummy password/reset flow just because its address matches a pattern.
        && !await _context.Users.AnyAsync(user => user.Email == email && user.NeonAuthId != null);

    private async Task<IActionResult> RegisterDummyAsync(UserRegisterDto dto)
    {
        var email = NormalizeEmail(dto.Email)!;
        if (!AllowedEmail(email)) return BadRequest("Use a supported test email domain.");
        if (string.IsNullOrWhiteSpace(dto.FullName) || string.IsNullOrWhiteSpace(dto.Password) || dto.Password.Length < 6)
            return BadRequest("Full name and a password of at least 6 characters are required.");
        if (await _context.Users.AnyAsync(user => user.Email == email)) return Conflict("This test email is already registered. Sign in or use Forgot Password.");
        _context.Users.Add(new Models.User
        {
            Email = email, FullName = dto.FullName.Trim(), PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
            Role = _institutionalRoleByDomain[email.Split('@').Last()], IsEmailVerified = true
        });
        await _context.SaveChangesAsync();
        return Ok(new { message = "Test account created. No real inbox is required. Sign in to continue.", requiresVerification = false, testAccount = true });
    }

    private async Task<IActionResult> ForgotDummyAsync(ForgotPasswordRequestDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        var user = await _context.Users.SingleOrDefaultAsync(user => user.Email == email && user.NeonAuthId == null);
        if (user is not null && (!user.LastResetCodeSentAt.HasValue || (DateTime.UtcNow - user.LastResetCodeSentAt.Value).TotalSeconds >= ResendCooldownSeconds))
        {
            // Public test-only code; never used for a real or managed Neon identity.
            user.PasswordResetCodeHash = BCrypt.Net.BCrypt.HashPassword("000000");
            user.PasswordResetCodeExpiresAt = DateTime.UtcNow.AddMinutes(5);
            user.PasswordResetAttempts = 0;
            user.LastResetCodeSentAt = DateTime.UtcNow;
            user.PasswordResetToken = null;
            user.PasswordResetTokenExpiresAt = null;
            await _context.SaveChangesAsync();
        }
        return Ok(new { message = "For this dummy test account, use test reset code 000000. No email is sent.", testAccount = true });
    }
}
