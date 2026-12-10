using System.Security.Claims;
using System.Security.Cryptography;
using AcademicSentinel.Server.DTOs;
using AcademicSentinel.Server.Models;
using AcademicSentinel.Server.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AcademicSentinel.Server.Controllers;

public partial class AuthController
{
    private IActionResult NeonError(NeonAuthReply result)
    {
        if (result.Status >= 500) return StatusCode(503, new { code = "AUTH_UNAVAILABLE", message = "The authentication service is unavailable. Please try again shortly." });
        if (result.Status == 429) return StatusCode(429, new { message = "Too many attempts. Please wait before trying again." });
        if (result.Code == "EMAIL_NOT_VERIFIED") return StatusCode(403, new { code = "EMAIL_NOT_VERIFIED", message = "Verify your email before signing in." });
        if (result.Code is "USER_ALREADY_EXISTS" or "USER_ALREADY_EXISTS_USE_ANOTHER_EMAIL") return Conflict("This email is already registered. Sign in, verify your email, or use Forgot Password.");
        if (result.Code is "PASSWORD_TOO_SHORT" or "PASSWORD_TOO_LONG") return BadRequest("Use a password between 8 and 128 characters.");
        return StatusCode(result.Status is 401 or 403 ? 401 : 400, new { message = "The credentials or verification code are invalid or expired. Check your details and try again." });
    }

    private static bool AllowedEmail(string? email) => email is not null && _institutionalRoleByDomain.ContainsKey(email.Split('@').Last());

    private async Task<IActionResult> NeonRegisterAsync(UserRegisterDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        if (!AllowedEmail(email)) return BadRequest("Registration requires @fit.edu.ph, @feutech.edu.ph, or @gmail.com.");
        if (string.IsNullOrWhiteSpace(dto.FullName)) return BadRequest("Full name is required.");
        if (string.IsNullOrWhiteSpace(dto.Password) || dto.Password.Length is < 8 or > 128) return BadRequest("Use a password between 8 and 128 characters.");
        var existing = await _context.Users.SingleOrDefaultAsync(user => user.Email == email);
        if (existing?.NeonAuthId is not null) return Conflict("This email is already registered. Sign in or use Forgot Password.");
        var result = await _neon!.PostAsync("sign-up/email", new { email, password = dto.Password, name = dto.FullName.Trim() });
        if (!result.Success) return NeonError(result);
        // Provision the application profile only after Neon verifies email ownership.
        // Never save a password, Neon session, or plaintext OTP in our Users table.
        return Ok(new { message = "Enter the verification code sent to your email.", email, role = _institutionalRoleByDomain[email!.Split('@').Last()] });
    }

    private async Task<Models.User?> LinkNeonUserAsync(NeonAuthReply result)
    {
        var email = NormalizeEmail(result.Email);
        if (!result.Verified || string.IsNullOrEmpty(result.Subject) || !AllowedEmail(email)) return null;
        var user = await _context.Users.SingleOrDefaultAsync(value => value.NeonAuthId == result.Subject);
        if (user is not null && user.Email != email)
        {
            if (_institutionalRoleByDomain[email!.Split('@').Last()] != user.Role || IsDummyEmail(email)
                || await _context.Users.AnyAsync(value => value.Email == email && value.Id != user.Id)) return null;
            // Recover cleanly if Neon completed an email change but the following
            // application database write was interrupted. The verified subject is stable.
            user.Email = email!;
        }
        user ??= await _context.Users.SingleOrDefaultAsync(value => value.Email == email);
        if (user?.NeonAuthId is not null && user.NeonAuthId != result.Subject) return null;
        if (user is null)
        {
            user = new Models.User { Email = email!, FullName = result.Name ?? email!, Role = _institutionalRoleByDomain[email!.Split('@').Last()] };
            _context.Users.Add(user);
        }
        user.NeonAuthId = result.Subject;
        user.IsEmailVerified = true;
        user.PasswordHash = "";
        user.EmailVerificationCodeHash = null;
        user.EmailVerificationExpiresAt = null;
        await _context.SaveChangesAsync();
        return user;
    }

    private async Task<IActionResult> NeonVerifyEmailAsync(VerifyEmailCodeRequestDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        if (!AllowedEmail(email) || string.IsNullOrWhiteSpace(dto.Code)) return BadRequest("Email and code are required.");
        var result = await _neon!.PostAsync("email-otp/verify-email", new { email, otp = dto.Code });
        if (!result.Success) return NeonError(result);
        if (NormalizeEmail(result.Email) != email || await LinkNeonUserAsync(result) is null) return Unauthorized("Email verification failed.");
        return Ok(new { success = true, message = "Email verified. You can now sign in." });
    }

    private async Task<IActionResult> NeonResendAsync(ResendVerificationCodeRequestDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        if (!AllowedEmail(email)) return BadRequest("Please enter a valid supported email address.");
        var result = await _neon!.PostAsync("email-otp/send-verification-otp", new { email, type = "email-verification" });
        if (!result.Success) return NeonError(result);
        return Ok(new { message = "If the account is pending verification, a new code has been sent." });
    }

    private async Task<IActionResult> NeonLoginAsync(UserLoginDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        if (!AllowedEmail(email) || string.IsNullOrWhiteSpace(dto.Password)) return Unauthorized("Invalid email or password.");
        var result = await _neon!.PostAsync("sign-in/email", new { email, password = dto.Password });
        if (!result.Success)
        {
            // One-time migration of an existing BCrypt identity using a proven current
            // password. Neon takes ownership; email must be verified there before login.
            var legacy = await _context.Users.SingleOrDefaultAsync(user => user.Email == email && user.NeonAuthId == null);
            if (result.Status is 400 or 401 && legacy is not null && !string.IsNullOrEmpty(legacy.PasswordHash)
                && BCrypt.Net.BCrypt.Verify(dto.Password, legacy.PasswordHash))
            {
                var migrated = await _neon.PostAsync("sign-up/email", new { email, password = dto.Password, name = legacy.FullName });
                if (migrated.Success) return StatusCode(403, new { code = "EMAIL_NOT_VERIFIED", message = "Enter the Neon verification code sent to your email to finish migrating your account." });
                return NeonError(migrated);
            }
            return NeonError(result);
        }
        if (NormalizeEmail(result.Email) != email || !result.Verified || string.IsNullOrEmpty(result.Cookie))
            return Unauthorized("Email verification is required.");
        var linked = await LinkNeonUserAsync(result);
        if (linked is null) return Unauthorized("This identity could not be linked to an Academic Sentinel account.");
        var response = await CompleteLoginAsync(linked, dto, result.Cookie);
        if (response is not OkObjectResult) await _neon.PostAsync("sign-out", new { }, result.Cookie);
        return response;
    }

    private async Task<IActionResult> NeonForgotAsync(ForgotPasswordRequestDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        if (!AllowedEmail(email)) return BadRequest("Please enter a valid supported email address.");
        var result = await _neon!.PostAsync("email-otp/request-password-reset", new { email });
        if (!result.Success) return NeonError(result);
        // Invalidate our earlier continuation ticket when a new code is requested.
        await _context.Users.Where(user => user.Email == email).ExecuteUpdateAsync(update => update
            .SetProperty(user => user.PasswordResetToken, (string?)null)
            .SetProperty(user => user.PasswordResetTokenExpiresAt, (DateTime?)null));
        return Ok(new { message = "If the account exists, a verification code has been sent." });
    }

    private async Task<IActionResult> NeonVerifyResetAsync(VerifyResetCodeRequestDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        if (!AllowedEmail(email) || string.IsNullOrWhiteSpace(dto.Code)) return BadRequest("Email and code are required.");
        var result = await _neon!.PostAsync("email-otp/check-verification-otp", new { email, otp = dto.Code, type = "forget-password" });
        if (!result.Success) return NeonError(result);
        if (!result.Acknowledged) return Unauthorized("Invalid or expired verification code.");
        var user = await _context.Users.SingleOrDefaultAsync(user => user.Email == email && user.NeonAuthId != null);
        if (user is null) return Unauthorized("Finish email verification before resetting your password.");
        // Preserve the installed WPF app's code -> reset-token -> password contract.
        // The Neon OTP is encrypted inside the opaque continuation, never exposed as a token.
        var ticket = _protection!.CreateProtector("AcademicSentinel.NeonReset.v1").Protect(email + "\n" + dto.Code + "\n" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        user.PasswordResetToken = HashResetToken(ticket);
        user.PasswordResetTokenExpiresAt = DateTime.UtcNow.AddMinutes(5);
        await _context.SaveChangesAsync();
        return Ok(new VerifyResetCodeResponseDto { Success = true, ResetToken = ticket });
    }

    private async Task<IActionResult> NeonResetAsync(ResetPasswordRequestDto dto)
    {
        var email = NormalizeEmail(dto.Email);
        if (!AllowedEmail(email) || string.IsNullOrWhiteSpace(dto.ResetToken)) return BadRequest("Email and reset token are required.");
        if (string.IsNullOrWhiteSpace(dto.NewPassword) || dto.NewPassword.Length is < 8 or > 128) return BadRequest("Use a password between 8 and 128 characters.");
        string[] ticket;
        try { ticket = _protection!.CreateProtector("AcademicSentinel.NeonReset.v1").Unprotect(dto.ResetToken).Split('\n'); }
        catch (CryptographicException) { return Unauthorized("Invalid or expired reset session."); }
        if (ticket.Length != 3 || ticket[0] != email) return Unauthorized("Invalid or expired reset session.");
        var hash = HashResetToken(dto.ResetToken);
        var claimed = await _context.Users.Where(user => user.Email == email && user.NeonAuthId != null
            && user.PasswordResetToken == hash && user.PasswordResetTokenExpiresAt > DateTime.UtcNow)
            .ExecuteUpdateAsync(update => update.SetProperty(user => user.PasswordResetToken, (string?)null)
                .SetProperty(user => user.PasswordResetTokenExpiresAt, (DateTime?)null));
        if (claimed != 1) return Unauthorized("Invalid or expired reset session.");
        var result = await _neon!.PostAsync("email-otp/reset-password", new { email, otp = ticket[1], password = dto.NewPassword });
        if (!result.Success) return NeonError(result);
        if (!result.Acknowledged) return StatusCode(503, new { message = "Password reset could not be confirmed. Request a new code and try again." });
        await _context.Users.Where(user => user.Email == email).ExecuteUpdateAsync(update => update
            .SetProperty(user => user.IsLoggedIn, false).SetProperty(user => user.CurrentDeviceId, (string?)null));
        return Ok(new { message = "Password reset successful. Sign in with your new password." });
    }

    private string? NeonCookie()
    {
        var value = User.FindFirstValue("neon_session");
        if (value is null) return null;
        try { return _protection!.CreateProtector("AcademicSentinel.NeonSession.v1").Unprotect(value); }
        catch (CryptographicException) { return null; }
    }

    private async Task<IActionResult> NeonChangePasswordAsync(ChangePasswordDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.CurrentPassword) || string.IsNullOrWhiteSpace(dto.NewPassword)
            || dto.NewPassword.Length is < 8 or > 128) return BadRequest("Enter your current password and a new password between 8 and 128 characters.");
        if (dto.CurrentPassword == dto.NewPassword) return BadRequest("New password must be different from the current password.");
        var cookie = NeonCookie();
        if (cookie is null) return Unauthorized("Sign in again before changing your password.");
        var result = await _neon!.PostAsync("change-password", new { currentPassword = dto.CurrentPassword, newPassword = dto.NewPassword, revokeOtherSessions = true }, cookie);
        if (!result.Success) return NeonError(result);
        var id = GetCurrentUserId();
        var user = await _context.Users.SingleOrDefaultAsync(user => user.Id == id);
        if (user?.NeonAuthId is null || !result.Verified || result.Subject != user.NeonAuthId) return Unauthorized("Password change could not be confirmed. Sign in again.");
        await _context.Users.Where(user => user.Id == id).ExecuteUpdateAsync(update => update
            .SetProperty(user => user.PasswordResetToken, (string?)null).SetProperty(user => user.PasswordResetTokenExpiresAt, (DateTime?)null));
        // Neon rotates the current session cookie when changing a password.
        // Refresh our bridge JWT so this device stays signed in as other
        // sessions are revoked. Never continue using the old cookie.
        if (string.IsNullOrEmpty(result.Cookie)) return StatusCode(503, new { message = "Password changed. Please sign in again with the new password." });
        return await CompleteLoginAsync(user, new() { DeviceId = user.CurrentDeviceId ?? "" }, result.Cookie);
    }

}
