using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using AcademicSentinel.Server.Data;
using AcademicSentinel.Server.Models;
using AcademicSentinel.Server.DTOs;
using AcademicSentinel.Server.Services;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace AcademicSentinel.Server.Controllers;

[Route("api/[controller]")]
[ApiController]
public partial class AuthController : ControllerBase
{
    private readonly AppDbContext _context;
    private readonly IConfiguration _configuration;
    private readonly IEmailSender _emailSender;
    private readonly ILogger<AuthController> _logger;
    private readonly INeonAuthService? _neon;
    private readonly IDataProtectionProvider? _protection;

    public AuthController(AppDbContext context, IConfiguration configuration, IEmailSender emailSender, ILogger<AuthController> logger,
        INeonAuthService? neon = null, IDataProtectionProvider? protection = null)
    {
        _context = context;
        _configuration = configuration;
        _emailSender = emailSender;
        _logger = logger;
        _neon = neon;
        _protection = protection;
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] UserLoginDto loginDto)
    {
        if (_neon?.Enabled == true && !await UsesDummyAccountAsync(NormalizeEmail(loginDto.Email))) return await NeonLoginAsync(loginDto);
        var normalizedEmail = NormalizeEmail(loginDto.Email);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return Unauthorized("Invalid email or password.");
        }

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);

        if (user?.NeonAuthId is not null)
            return StatusCode(503, new { message = "Neon Auth must be configured to sign in to this account." });

        if (user == null || !BCrypt.Net.BCrypt.Verify(loginDto.Password, user.PasswordHash))
        {
            return Unauthorized("Invalid email or password.");
        }

        if (!user.IsEmailVerified)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "EMAIL_NOT_VERIFIED",
                message = "Verify your email before signing in."
            });
        }

        return await CompleteLoginAsync(user, loginDto);
    }

    private async Task<IActionResult> CompleteLoginAsync(Models.User user, UserLoginDto loginDto, string? neonCookie = null)
    {
        // ============================================================
        // SINGLE-DEVICE SESSION LOCK (HARDWARE-BOUND)
        // ============================================================
        // Refuse a second concurrent login while the account row is
        // already marked IsLoggedIn. Lock identity is now the
        // CurrentDeviceId (Environment.MachineName from the WPF
        // client), not just a boolean — this closes the dashboard
        // gap where the previous SessionParticipants-based check
        // mistook a logged-in-but-idle user for a crashed one.
        //
        // Decision flow on a contested login:
        //   1. Stale-lock window (15 min) elapsed → reclaim silently.
        //   2. Same DeviceId → ghost-lock recovery. The user's
        //      previous session on THIS exact machine crashed; let
        //      them back in and overwrite the lock.
        //   3. Different DeviceId (or empty) → strict 409 refusal.
        //      They must log out of the other device first or wait
        //      out the stale window.
        //
        // Backup defences still in play:
        //   • DisconnectService.HandleDisconnectAsync clears the flag
        //     when the SAC's SignalR session is finalized.
        //   • The 15-minute stale-window backstop above releases
        //     accounts whose disconnect path never fired.
        const int staleLockMinutes = 15;
        bool lockIsStale = user.LastLoginAt.HasValue
            && (DateTime.UtcNow - user.LastLoginAt.Value).TotalMinutes >= staleLockMinutes;

        if (user.IsLoggedIn && !lockIsStale)
        {
            // Same physical machine — ghost recovery.
            bool sameDevice = !string.IsNullOrWhiteSpace(loginDto.DeviceId)
                && string.Equals(loginDto.DeviceId, user.CurrentDeviceId, StringComparison.OrdinalIgnoreCase);

            if (!sameDevice)
            {
                _logger.LogWarning(
                    "Login blocked for {Email} — account locked to device '{CurrentDevice}', attempted from '{NewDevice}'.",
                    user.Email,
                    string.IsNullOrEmpty(user.CurrentDeviceId) ? "(unknown)" : user.CurrentDeviceId,
                    string.IsNullOrEmpty(loginDto.DeviceId) ? "(unknown)" : loginDto.DeviceId);
                return StatusCode(StatusCodes.Status409Conflict, new
                {
                    code = "ALREADY_LOGGED_IN",
                    message = "This account is currently active on another device. Please log out of that device first."
                });
            }

            // Same machine — ghost-lock bypass. Logged at Info level
            // so a spike in these events surfaces a higher rate of
            // client crashes.
            _logger.LogInformation(
                "Ghost-lock bypass for {Email} (id={UserId}) — recovered from same device '{DeviceId}'.",
                user.Email, user.Id, loginDto.DeviceId);
        }

        // Claim the lock, bind it to this device, stamp the time.
        // Companion /logout clears all three; the stale-lock window
        // releases accounts that never reached /logout.
        user.IsLoggedIn       = true;
        user.LastLoginAt      = DateTime.UtcNow;
        user.CurrentDeviceId  = string.IsNullOrWhiteSpace(loginDto.DeviceId) ? null : loginDto.DeviceId;
        await _context.SaveChangesAsync();

        var authClaims = new List<Claim>
    {
        new Claim(ClaimTypes.Name, user.Email),
        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
        new Claim(ClaimTypes.Role, user.Role),
        new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
    };

        var authSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_configuration["Jwt:Key"]!));

        if (neonCookie is not null)
        {
            authClaims.Add(new Claim("neon_subject", user.NeonAuthId!));
            authClaims.Add(new Claim("neon_session", _protection!.CreateProtector("AcademicSentinel.NeonSession.v1").Protect(neonCookie)));
        }

        var token = new JwtSecurityToken(
            issuer: _configuration["Jwt:Issuer"],
            audience: _configuration["Jwt:Audience"],
            expires: DateTime.Now.AddHours(8), // spec v4: 8-hour token lifetime
            claims: authClaims,
            signingCredentials: new SigningCredentials(authSigningKey, SecurityAlgorithms.HmacSha256)
        );

        return Ok(new
        {
            Token = new JwtSecurityTokenHandler().WriteToken(token),
            Id = user.Id,
            Email = user.Email,
            // FullName must be returned verbatim from the User row.
            // Previously this field was missing from the Login response
            // — the client's UserResponseDto then deserialized FullName
            // as "" and both dashboards (Student + Teacher) fell back
            // to Email.Split('@')[0], which produced names like
            // "student" or "test" instead of the actual registered
            // "student test" / "teacher test". Storage and the
            // /profile endpoint were always correct; only this
            // response shape was incomplete.
            FullName = user.FullName,
            Role = user.Role,
            // Clean assignment without citation tags
            ProfileImageUrl = user.ProfileImageUrl
        });
    }

    // POST /api/auth/logout
    // Releases the single-device session lock claimed by /login.
    // Required for the new IsLoggedIn flow — without it a clean
    // sign-out would otherwise leave the row locked until the
    // stale-lock window (8h) elapsed. The endpoint is idempotent:
    // calling it twice / when not logged in is still 200 OK.
    // Defends against partial sign-outs by ignoring user-not-found
    // and clearing the flag whatever its current value.
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout()
    {
        var userIdString = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!int.TryParse(userIdString, out var userId))
            return Ok(new { message = "Logged out." });

        var user = await _context.Users.FindAsync(userId);
        if (user != null)
        {
            if (_neon?.Enabled == true && NeonCookie() is { } cookie)
                await _neon.PostAsync("sign-out", new { }, cookie);
            user.IsLoggedIn      = false;
            user.CurrentDeviceId = null;   // release the hardware binding
            await _context.SaveChangesAsync();
            _logger.LogInformation("User {Email} logged out — single-device lock released.", user.Email);
        }
        return Ok(new { message = "Logged out." });
    }

    // Instructor registration requires an institutional domain. Other
    // allowed addresses always receive the Student role, regardless of input.
    private static readonly Dictionary<string, string> _institutionalRoleByDomain =
        new(StringComparer.OrdinalIgnoreCase)
        {
            { "fit.edu.ph",     "Student" },
            { "feutech.edu.ph", "Instructor" },
            { "gmail.com", "Student" },
        };

    private const int VerificationCodeTtlMinutes = 10;
    private const int ResetCodeTtlMinutes        = 10;
    private const int MaxCodeAttempts            = 5;
    private const int ResendCooldownSeconds      = 30;

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] UserRegisterDto registerDto)
    {
        if (await UsesDummyAccountAsync(NormalizeEmail(registerDto.Email))) return await RegisterDummyAsync(registerDto);
        if (_neon?.Enabled == true) return await NeonRegisterAsync(registerDto);
        if (string.IsNullOrWhiteSpace(registerDto.FullName))
            return BadRequest("Full name is required.");

        var email = NormalizeEmail(registerDto.Email);
        if (string.IsNullOrWhiteSpace(email))
            return BadRequest("Please enter a valid email address.");

        var domain = email.Split('@').Last();
        if (!_institutionalRoleByDomain.TryGetValue(domain, out var role))
            return BadRequest("Registration requires @fit.edu.ph, @feutech.edu.ph, or @gmail.com.");

        if (string.IsNullOrWhiteSpace(registerDto.Password) || registerDto.Password.Length < 6)
            return BadRequest("Password must be at least 6 characters long.");

        // Never rotate credentials, identity, or roles through registration.
        if (await _context.Users.AnyAsync(u => u.Email == email))
            return Conflict("This email is already registered. Sign in, verify your email, or use Forgot Password.");

        if (!_emailSender.IsConfigured)
            return EmailUnavailable();

        var code = GenerateSixDigitCode();
        var user = new User
        {
            Email = email,
            FullName = registerDto.FullName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(registerDto.Password),
            Role = role,
            CreatedAt = DateTime.UtcNow,
            IsEmailVerified = false,
            EmailVerificationCodeHash = BCrypt.Net.BCrypt.HashPassword(code),
            EmailVerificationExpiresAt = DateTime.UtcNow.AddMinutes(VerificationCodeTtlMinutes),
            LastVerificationCodeSentAt = DateTime.UtcNow
        };

        try
        {
            await _emailSender.SendEmailVerificationCodeAsync(email, code);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Registration verification email could not be delivered.");
            return EmailUnavailable();
        }

        _context.Users.Add(user);
        await _context.SaveChangesAsync();
        return Ok(new { message = "Enter the verification code sent to your institutional email.", email, role });
    }

    [HttpPost("verify-email-code")]
    public async Task<IActionResult> VerifyEmailCode([FromBody] VerifyEmailCodeRequestDto dto)
    {
        if (await UsesDummyAccountAsync(NormalizeEmail(dto.Email)))
            return await _context.Users.AnyAsync(user => user.Email == NormalizeEmail(dto.Email) && user.NeonAuthId == null && user.IsEmailVerified)
                ? Ok(new { success = true, message = "This dummy account is ready. Sign in to continue." }) : Unauthorized("Test account not found.");
        if (_neon?.Enabled == true) return await NeonVerifyEmailAsync(dto);
        var normalizedEmail = NormalizeEmail(dto?.Email);
        if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrWhiteSpace(dto?.Code))
        {
            return BadRequest("Email and verification code are required.");
        }

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);
        if (user == null
            || user.IsEmailVerified
            || string.IsNullOrWhiteSpace(user.EmailVerificationCodeHash)
            || user.EmailVerificationExpiresAt == null)
        {
            // Same generic response for "no such pending account" and
            // "bad code" to avoid leaking which emails are registered.
            return Unauthorized("Invalid or expired verification code.");
        }

        if (user.EmailVerificationExpiresAt < DateTime.UtcNow)
        {
            user.EmailVerificationCodeHash  = null;
            user.EmailVerificationExpiresAt = null;
            user.EmailVerificationAttempts  = 0;
            await _context.SaveChangesAsync();
            return Unauthorized("Invalid or expired verification code.");
        }

        if (user.EmailVerificationAttempts >= MaxCodeAttempts)
        {
            // Lock the current code; require a resend.
            user.EmailVerificationCodeHash  = null;
            user.EmailVerificationExpiresAt = null;
            user.EmailVerificationAttempts  = 0;
            await _context.SaveChangesAsync();
            return Unauthorized("Too many incorrect attempts. Request a new verification code.");
        }

        if (!BCrypt.Net.BCrypt.Verify(dto.Code, user.EmailVerificationCodeHash))
        {
            user.EmailVerificationAttempts++;
            await _context.SaveChangesAsync();
            return Unauthorized("Invalid or expired verification code.");
        }

        // Code valid → flip the row to verified, scrub all code state.
        user.IsEmailVerified             = true;
        user.EmailVerificationCodeHash   = null;
        user.EmailVerificationExpiresAt  = null;
        user.EmailVerificationAttempts   = 0;
        await _context.SaveChangesAsync();

        _logger.LogInformation("User {Email} verified email.", user.Email);

        return Ok(new { success = true, message = "Email verified. You can now sign in." });
    }

    [HttpPost("resend-verification-code")]
    public async Task<IActionResult> ResendVerificationCode([FromBody] ResendVerificationCodeRequestDto dto)
    {
        if (await UsesDummyAccountAsync(NormalizeEmail(dto.Email))) return Ok(new { message = "Dummy accounts do not require inbox verification." });
        if (_neon?.Enabled == true) return await NeonResendAsync(dto);
        var normalizedEmail = NormalizeEmail(dto?.Email);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return BadRequest("Email is required.");
        }

        if (!_emailSender.IsConfigured)
            return EmailUnavailable();

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);

        // Generic response — never confirm whether the email exists or
        // whether the account is already verified.
        var genericResponse = Ok(new { message = "If the account exists and is pending verification, a new code has been sent." });

        if (user == null || user.IsEmailVerified) return genericResponse;

        // Resend cooldown — prevent code-flooding attacks and inbox abuse.
        if (user.LastVerificationCodeSentAt.HasValue
            && (DateTime.UtcNow - user.LastVerificationCodeSentAt.Value).TotalSeconds < ResendCooldownSeconds)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = $"Please wait {ResendCooldownSeconds} seconds between resend requests."
            });
        }

        var code = GenerateSixDigitCode();
        try
        {
            await _emailSender.SendEmailVerificationCodeAsync(user.Email, code);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resend verification email.");
            return genericResponse;
        }

        user.EmailVerificationCodeHash = BCrypt.Net.BCrypt.HashPassword(code);
        user.EmailVerificationExpiresAt = DateTime.UtcNow.AddMinutes(VerificationCodeTtlMinutes);
        user.EmailVerificationAttempts = 0;
        user.LastVerificationCodeSentAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return genericResponse;
    }

    private static ObjectResult EmailUnavailable() => new(new
    {
        code = "EMAIL_UNAVAILABLE",
        message = "Email delivery is unavailable. Please contact the administrator or try again later."
    }) { StatusCode = StatusCodes.Status503ServiceUnavailable };

    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequestDto dto)
    {
        if (await UsesDummyAccountAsync(NormalizeEmail(dto.Email))) return await ForgotDummyAsync(dto);
        if (_neon?.Enabled == true) return await NeonForgotAsync(dto);
        var email = NormalizeEmail(dto.Email);
        if (string.IsNullOrWhiteSpace(email))
            return BadRequest("Email is required.");

        if (!_emailSender.IsConfigured)
            return EmailUnavailable();

        var genericResponse = Ok(new { message = "If the account exists, a verification code has been sent." });
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user == null || (user.LastResetCodeSentAt.HasValue
            && (DateTime.UtcNow - user.LastResetCodeSentAt.Value).TotalSeconds < ResendCooldownSeconds))
            return genericResponse;

        var code = GenerateSixDigitCode();
        try
        {
            await _emailSender.SendPasswordResetCodeAsync(user.Email, user.FullName, code);
        }
        catch (Exception ex)
        {
            // Keep the same response for known and unknown accounts.
            _logger.LogError(ex, "Password reset email could not be delivered.");
            return genericResponse;
        }

        user.PasswordResetCodeHash = BCrypt.Net.BCrypt.HashPassword(code);
        user.PasswordResetCodeExpiresAt = DateTime.UtcNow.AddMinutes(ResetCodeTtlMinutes);
        user.PasswordResetAttempts = 0;
        user.LastResetCodeSentAt = DateTime.UtcNow;
        user.PasswordResetToken = null;
        user.PasswordResetTokenExpiresAt = null;
        await _context.SaveChangesAsync();
        return genericResponse;
    }

    [HttpPost("verify-reset-code")]
    public async Task<IActionResult> VerifyResetCode([FromBody] VerifyResetCodeRequestDto dto)
    {
        if (_neon?.Enabled == true && !await UsesDummyAccountAsync(NormalizeEmail(dto.Email))) return await NeonVerifyResetAsync(dto);
        var normalizedEmail = NormalizeEmail(dto.Email);
        if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrWhiteSpace(dto.Code))
        {
            return BadRequest("Email and code are required.");
        }

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);

        // Entry-line diagnostic. Logs only non-sensitive metadata: the
        // length of the entered code (NOT the code itself), whether a
        // reset-code hash currently exists for this user, the stored
        // expiry timestamp, and the attempt counter. Together with the
        // per-branch reject logs below this is enough to identify
        // which of the four 401 paths a real failure hits without ever
        // writing the secret to disk.
        _logger.LogInformation(
            "VerifyResetCode: email={Email} codeLength={CodeLength} hashPresent={HashPresent} expiresAt={ExpiresAt:O} attempts={Attempts}",
            normalizedEmail,
            dto.Code?.Length ?? 0,
            user != null && !string.IsNullOrWhiteSpace(user.PasswordResetCodeHash),
            user?.PasswordResetCodeExpiresAt,
            user?.PasswordResetAttempts);

        if (user == null || string.IsNullOrWhiteSpace(user.PasswordResetCodeHash) || user.PasswordResetCodeExpiresAt == null)
        {
            _logger.LogInformation(
                "VerifyResetCode: rejecting {Email} — no active reset state (userFound={UserFound}, hashPresent={HashPresent}, expiryPresent={ExpiryPresent}).",
                normalizedEmail,
                user != null,
                user != null && !string.IsNullOrWhiteSpace(user.PasswordResetCodeHash),
                user?.PasswordResetCodeExpiresAt != null);
            return Unauthorized("Invalid or expired verification code.");
        }

        if (user.PasswordResetCodeExpiresAt < DateTime.UtcNow)
        {
            _logger.LogInformation(
                "VerifyResetCode: rejecting {Email} — code expired at {ExpiresAt:O} (now {Now:O}).",
                user.Email, user.PasswordResetCodeExpiresAt, DateTime.UtcNow);
            user.PasswordResetCodeHash = null;
            user.PasswordResetCodeExpiresAt = null;
            await _context.SaveChangesAsync();
            return Unauthorized("Invalid or expired verification code.");
        }

        if (user.PasswordResetAttempts >= MaxCodeAttempts)
        {
            _logger.LogInformation(
                "VerifyResetCode: rejecting {Email} — attempt counter locked at {Attempts}/{Max}; code cleared, fresh /forgot-password required.",
                user.Email, user.PasswordResetAttempts, MaxCodeAttempts);
            // Lock current code; require a new /forgot-password call.
            user.PasswordResetCodeHash      = null;
            user.PasswordResetCodeExpiresAt = null;
            user.PasswordResetAttempts      = 0;
            await _context.SaveChangesAsync();
            return Unauthorized("Too many incorrect attempts. Request a new reset code.");
        }

        if (!BCrypt.Net.BCrypt.Verify(dto.Code, user.PasswordResetCodeHash))
        {
            user.PasswordResetAttempts++;
            await _context.SaveChangesAsync();
            _logger.LogInformation(
                "VerifyResetCode: rejecting {Email} — BCrypt mismatch (attempt {Attempt}/{Max}).",
                user.Email, user.PasswordResetAttempts, MaxCodeAttempts);
            return Unauthorized("Invalid or expired verification code.");
        }

        var resetToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        user.PasswordResetToken          = HashResetToken(resetToken);
        user.PasswordResetTokenExpiresAt = DateTime.UtcNow.AddMinutes(15);
        user.PasswordResetCodeHash       = null;
        user.PasswordResetCodeExpiresAt  = null;
        user.PasswordResetAttempts       = 0;

        await _context.SaveChangesAsync();

        _logger.LogInformation(
            "VerifyResetCode: accepted {Email} — reset token issued (expires {TokenExpiresAt:O}).",
            user.Email, user.PasswordResetTokenExpiresAt);

        return Ok(new VerifyResetCodeResponseDto
        {
            Success = true,
            ResetToken = resetToken
        });
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequestDto dto)
    {
        if (_neon?.Enabled == true && !await UsesDummyAccountAsync(NormalizeEmail(dto.Email))) return await NeonResetAsync(dto);
        var normalizedEmail = NormalizeEmail(dto.Email);
        if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrWhiteSpace(dto.NewPassword) || string.IsNullOrWhiteSpace(dto.ResetToken))
        {
            return BadRequest("Email, new password, and reset token are required.");
        }

        if (dto.NewPassword.Length < 6)
        {
            return BadRequest("Password must be at least 6 characters long.");
        }

        var tokenHash = HashResetToken(dto.ResetToken);
        var passwordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
        var now = DateTime.UtcNow;
        // Atomic consumption prevents concurrent requests from reusing a token.
        int updated = await _context.Users
            .Where(u => u.Email == normalizedEmail && u.PasswordResetToken == tokenHash
                && u.PasswordResetTokenExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(u => u.PasswordHash, passwordHash)
                .SetProperty(u => u.PasswordResetToken, (string?)null)
                .SetProperty(u => u.PasswordResetTokenExpiresAt, (DateTime?)null)
                .SetProperty(u => u.PasswordResetCodeHash, (string?)null)
                .SetProperty(u => u.PasswordResetCodeExpiresAt, (DateTime?)null)
                .SetProperty(u => u.PasswordResetAttempts, 0)
                .SetProperty(u => u.IsLoggedIn, false)
                .SetProperty(u => u.CurrentDeviceId, (string?)null));

        return updated == 1
            ? Ok(new { message = "Password reset successful." })
            : Unauthorized("Invalid or expired reset session.");
    }

    private static string HashResetToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // ----------------------------------------------------------------
    // PROFILE ENDPOINTS (require authenticated user)
    // ----------------------------------------------------------------

    [Authorize]
    [HttpGet("profile")]
    public async Task<IActionResult> GetProfile()
    {
        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId.Value);
        if (user == null) return NotFound("User not found.");

        return Ok(new ProfileResponseDto
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            Role = user.Role,
            CreatedAt = user.CreatedAt,
            ProfileImageUrl = user.ProfileImageUrl
        });
    }

    [Authorize]
    [HttpPut("profile")]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileDto dto)
    {
        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        if (string.IsNullOrWhiteSpace(dto.FullName))
            return BadRequest("Full name is required.");

        var normalizedEmail = NormalizeEmail(dto.Email);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
            return BadRequest("Please enter a valid email address.");

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId.Value);
        if (user == null) return NotFound("User not found.");

        // If email is changing, ensure it isn't taken by someone else.
        if (!string.Equals(user.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase))
        {
            bool taken = await _context.Users.AnyAsync(u => u.Email == normalizedEmail && u.Id != user.Id);
            if (taken) return BadRequest("That email address is already in use.");
            if (IsDummyEmail(user.Email)) return BadRequest("Dummy test account email addresses are fixed. Create a real account to use another address.");
            if (_neon?.Enabled == true) return BadRequest("Neon Auth does not currently support self-service login email changes. Your login email was not changed.");
        }

        user.FullName = dto.FullName.Trim();
        user.Email = normalizedEmail;

        await _context.SaveChangesAsync();

        _logger.LogInformation("User {UserId} updated profile.", user.Id);

        return Ok(new ProfileResponseDto
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            Role = user.Role,
            CreatedAt = user.CreatedAt,
            ProfileImageUrl = user.ProfileImageUrl
        });
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto dto)
    {
        var currentEmail = GetCurrentUserId() is { } currentId ? await _context.Users.Where(user => user.Id == currentId).Select(user => user.Email).SingleOrDefaultAsync() : null;
        if (_neon?.Enabled == true && !await UsesDummyAccountAsync(currentEmail)) return await NeonChangePasswordAsync(dto);
        var userId = GetCurrentUserId();
        if (userId == null) return Unauthorized();

        if (string.IsNullOrWhiteSpace(dto.CurrentPassword) || string.IsNullOrWhiteSpace(dto.NewPassword))
            return BadRequest("Current and new passwords are required.");

        if (dto.NewPassword.Length < 6)
            return BadRequest("New password must be at least 6 characters long.");

        if (string.Equals(dto.CurrentPassword, dto.NewPassword, StringComparison.Ordinal))
            return BadRequest("New password must be different from the current password.");

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId.Value);
        if (user == null) return NotFound("User not found.");

        if (!BCrypt.Net.BCrypt.Verify(dto.CurrentPassword, user.PasswordHash))
            return Unauthorized("Current password is incorrect.");

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);

        // Invalidate any pending reset tokens to prevent stale-token reuse.
        user.PasswordResetToken = null;
        user.PasswordResetTokenExpiresAt = null;
        user.PasswordResetCodeHash = null;
        user.PasswordResetCodeExpiresAt = null;

        await _context.SaveChangesAsync();

        _logger.LogInformation("User {UserId} changed their password.", user.Id);

        return Ok(new { message = "Password changed successfully." });
    }

    private int? GetCurrentUserId()
    {
        var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(idClaim, out var id) ? id : null;
    }

    private static string GenerateSixDigitCode()
    {
        // Generates values from 100000 to 999999
        return RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
    }

    private static string? NormalizeEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        try
        {
            var parsed = new MailAddress(email.Trim());
            return parsed.Address.ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasResolvableDomain(string email)
    {
        try
        {
            var domain = email.Split('@').LastOrDefault();
            if (string.IsNullOrWhiteSpace(domain))
            {
                return false;
            }

            _ = Dns.GetHostEntry(domain);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
