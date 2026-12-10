using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using AcademicSentinel.Server.Controllers;
using AcademicSentinel.Server.Data;
using AcademicSentinel.Server.DTOs;
using AcademicSentinel.Server.Models;
using AcademicSentinel.Server.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class NeonAuthTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private AppDbContext _db = null!;
    private readonly FakeNeon _neon = new();
    private readonly IDataProtectionProvider _protection = new EphemeralDataProtectionProvider();
    private IConfiguration _config = null!;
    private AuthController _auth = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "test-only-key-32-bytes-minimum-for-app-jwt-signing",
            ["Jwt:Issuer"] = "tests", ["Jwt:Audience"] = "tests",
            ["Deployment:Mode"] = "Testing", ["TestAccounts:Enabled"] = "true",
            ["TestAccounts:AllowedEmails"] = "teacher@feutech.edu.ph,student@fit.edu.ph"
        }).Build();
        _auth = new(_db, _config, new AuthTests.CaptureMail { IsConfigured = false }, NullLogger<AuthController>.Instance, _neon, _protection);
        _auth.ControllerContext = new() { HttpContext = new DefaultHttpContext() };
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }
    private static NeonAuthReply Identity(string email, bool verified = true, string subject = "neon-user") => new()
    {
        Status = 200, Cookie = "__Secure-neon-auth.session_token=test-session",
        Data = JsonSerializer.SerializeToElement(new { user = new { id = subject, email, name = "Verified Name", emailVerified = verified } })
    };
    private static NeonAuthReply Success(bool success = true) => new() { Status = 200, Data = JsonSerializer.SerializeToElement(new { success }) };
    private static UserRegisterDto Registration(string email) => new() { Email = email, FullName = "New Account", Password = "Password123!", Role = "Instructor" };
    private async Task<User> Seed(string email = "real@fit.edu.ph", string? subject = "neon-user")
    {
        var user = new User { Email = email, FullName = "Existing Name", Role = email.EndsWith("@feutech.edu.ph") ? "Instructor" : "Student", IsEmailVerified = true, NeonAuthId = subject };
        _db.Users.Add(user); await _db.SaveChangesAsync(); return user;
    }

    [Theory]
    [InlineData("real@fit.edu.ph", "Student")]
    [InlineData("real@feutech.edu.ph", "Instructor")]
    [InlineData("real@gmail.com", "Student")]
    public async Task Registration_requires_managed_verification_then_login_preserves_wpf_contract(string email, string role)
    {
        _neon.Next = (route, _) => Identity(email, verified: route != "sign-up/email");
        Assert.IsType<OkObjectResult>(await _auth.Register(Registration(email)));
        Assert.Empty(await _db.Users.ToListAsync());
        Assert.IsType<OkObjectResult>(await _auth.VerifyEmailCode(new() { Email = email, Code = "123456" }));
        var user = await _db.Users.SingleAsync();
        Assert.Equal(role, user.Role); Assert.Equal("neon-user", user.NeonAuthId); Assert.Empty(user.PasswordHash);
        var response = Assert.IsType<OkObjectResult>(await _auth.Login(new() { Email = email, Password = "Password123!", DeviceId = "pc-1" }));
        var body = JsonSerializer.SerializeToElement(response.Value);
        Assert.Equal(user.Id, body.GetProperty("Id").GetInt32());
        Assert.Equal("Verified Name", body.GetProperty("FullName").GetString());
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(body.GetProperty("Token").GetString());
        Assert.Equal("neon-user", jwt.Claims.Single(claim => claim.Type == "neon_subject").Value);
        Assert.DoesNotContain("test-session", jwt.RawData);
        Assert.Equal(role, jwt.Claims.Single(claim => claim.Type == ClaimTypes.Role).Value);
    }

    [Fact]
    public async Task Unverified_or_different_neon_subject_cannot_take_existing_identity()
    {
        await Seed();
        _neon.Next = (_, _) => Identity("real@fit.edu.ph", verified: false);
        Assert.IsType<UnauthorizedObjectResult>(await _auth.Login(new() { Email = "real@fit.edu.ph", Password = "Password123!" }));
        _neon.Next = (_, _) => Identity("real@fit.edu.ph", subject: "attacker");
        Assert.IsType<UnauthorizedObjectResult>(await _auth.Login(new() { Email = "real@fit.edu.ph", Password = "Password123!" }));
        Assert.False((await _db.Users.SingleAsync()).IsLoggedIn);
    }

    [Fact]
    public async Task Existing_role_and_application_id_survive_linking()
    {
        var user = await Seed("real@feutech.edu.ph", subject: null); var id = user.Id;
        _neon.Next = (_, _) => Identity(user.Email);
        Assert.IsType<OkObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Password123!", DeviceId = "pc-1" }));
        Assert.Equal(id, user.Id); Assert.Equal("Instructor", user.Role); Assert.Equal("neon-user", user.NeonAuthId);
    }

    [Fact]
    public async Task Other_device_is_blocked_and_unused_neon_session_is_closed()
    {
        var user = await Seed(); user.IsLoggedIn = true; user.CurrentDeviceId = "pc-1"; user.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _neon.Next = (_, _) => Identity(user.Email);
        Assert.Equal(409, Assert.IsType<ObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Password123!", DeviceId = "pc-2" })).StatusCode);
        Assert.Equal("sign-out", _neon.Calls.Last().Route);
        Assert.Equal("pc-1", user.CurrentDeviceId);
    }

    [Fact]
    public async Task Legacy_password_can_start_migration_but_cannot_skip_neon_verification()
    {
        var user = await Seed(subject: null); user.PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"); await _db.SaveChangesAsync();
        _neon.Next = (route, _) => route == "sign-in/email" ? new() { Status = 401 } : Identity(user.Email, verified: false);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Password123!" })).StatusCode);
        Assert.False(user.IsLoggedIn); Assert.Null(user.NeonAuthId);
    }

    [Fact]
    public async Task Provider_outage_never_falls_back_to_a_local_password_or_creates_a_profile()
    {
        var user = await Seed(subject: null); user.PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"); await _db.SaveChangesAsync();
        _neon.Next = (_, _) => new() { Status = 503 };
        Assert.Equal(503, Assert.IsType<ObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Password123!" })).StatusCode);
        Assert.Single(_neon.Calls); Assert.False(user.IsLoggedIn);
        Assert.Equal(503, Assert.IsType<ObjectResult>(await _auth.Register(Registration("new@gmail.com"))).StatusCode);
        Assert.Single(await _db.Users.ToListAsync());
    }

    [Fact]
    public async Task Reset_ticket_is_encrypted_bound_to_email_and_consumed_once()
    {
        var user = await Seed();
        _neon.Next = (_, _) => Success();
        Assert.IsType<OkObjectResult>(await _auth.ForgotPassword(new() { Email = user.Email }));
        var verified = Assert.IsType<OkObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = "123456" }));
        var ticket = Assert.IsType<VerifyResetCodeResponseDto>(verified.Value).ResetToken;
        Assert.DoesNotContain("123456", ticket); Assert.NotEqual(ticket, user.PasswordResetToken);
        Assert.IsType<UnauthorizedObjectResult>(await _auth.ResetPassword(new() { Email = "other@gmail.com", NewPassword = "Changed123!", ResetToken = ticket }));
        Assert.IsType<OkObjectResult>(await _auth.ResetPassword(new() { Email = user.Email, NewPassword = "Changed123!", ResetToken = ticket }));
        Assert.IsType<UnauthorizedObjectResult>(await _auth.ResetPassword(new() { Email = user.Email, NewPassword = "Changed123!", ResetToken = ticket }));
        Assert.Single(_neon.Calls, call => call.Route == "email-otp/reset-password");
        Assert.Equal("123456", _neon.Calls.Single(call => call.Route == "email-otp/reset-password").Body.GetProperty("otp").GetString());
    }

    [Fact]
    public async Task Wrong_code_or_tampered_ticket_cannot_reset_password()
    {
        var user = await Seed(); _neon.Next = (_, _) => Success(false);
        Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = "wrong" }));
        Assert.Null(user.PasswordResetToken);
        Assert.IsType<UnauthorizedObjectResult>(await _auth.ResetPassword(new() { Email = user.Email, NewPassword = "Changed123!", ResetToken = "tampered" }));
        Assert.DoesNotContain(_neon.Calls, call => call.Route == "email-otp/reset-password");
    }

    [Fact]
    public async Task Revoked_managed_session_invalidates_existing_application_jwt()
    {
        var user = await Seed(); user.IsLoggedIn = true; await _db.SaveChangesAsync();
        var encrypted = _protection.CreateProtector("AcademicSentinel.NeonSession.v1").Protect("cookie");
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim("neon_subject", "neon-user"), new Claim("neon_session", encrypted) }));
        var validator = new NeonSessionValidator(_db, _neon, _protection, _config);
        _neon.Session = Identity(user.Email);
        Assert.True(await validator.ValidateAsync(principal));
        _neon.Session = new() { Status = 401 };
        Assert.False(await validator.ValidateAsync(principal));
        _neon.Session = new() { Status = 503 };
        Assert.False(await validator.ValidateAsync(principal));
    }

    [Fact]
    public async Task Password_change_rotates_bridge_token_to_the_new_neon_cookie()
    {
        var user = await Seed(); user.IsLoggedIn = true; user.CurrentDeviceId = "pc-1"; user.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        var oldCookie = _protection.CreateProtector("AcademicSentinel.NeonSession.v1").Protect("old-cookie");
        _auth.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim("neon_session", oldCookie) }));
        _neon.Next = (_, _) => Identity(user.Email);
        var response = Assert.IsType<OkObjectResult>(await _auth.ChangePassword(new() { CurrentPassword = "Password123!", NewPassword = "Changed123!" }));
        var token = JsonSerializer.SerializeToElement(response.Value).GetProperty("Token").GetString();
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        var currentCookie = _protection.CreateProtector("AcademicSentinel.NeonSession.v1").Unprotect(jwt.Claims.Single(claim => claim.Type == "neon_session").Value);
        Assert.Equal("__Secure-neon-auth.session_token=test-session", currentCookie);
        Assert.Equal("pc-1", user.CurrentDeviceId);
    }

    [Fact]
    public async Task Unsupported_profile_email_change_cannot_desynchronize_the_managed_identity()
    {
        var user = await Seed();
        var encrypted = _protection.CreateProtector("AcademicSentinel.NeonSession.v1").Protect("cookie");
        _auth.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim("neon_session", encrypted) }));
        _neon.Next = (_, _) => Success();
        Assert.IsType<BadRequestObjectResult>(await _auth.UpdateProfile(new() { Email = "new@gmail.com", FullName = "Updated" }));
        Assert.Equal("real@fit.edu.ph", user.Email);
        Assert.IsType<OkObjectResult>(await _auth.UpdateProfile(new() { Email = user.Email, FullName = "Updated" }));
        Assert.Equal("Updated", user.FullName); Assert.Equal("Student", user.Role);
    }

    [Fact]
    public async Task Existing_managed_identity_never_falls_back_when_neon_is_disabled()
    {
        var user = await Seed(); user.PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password123!"); await _db.SaveChangesAsync();
        var legacyController = new AuthController(_db, _config, new AuthTests.CaptureMail(), NullLogger<AuthController>.Instance);
        Assert.Equal(503, Assert.IsType<ObjectResult>(await legacyController.Login(new() { Email = user.Email, Password = "Password123!" })).StatusCode);
    }

    [Theory]
    [InlineData("teacher@feutech.edu.ph", "Instructor")]
    [InlineData("student@fit.edu.ph", "Student")]
    [InlineData("teacher1@feutech.edu.ph", "Instructor")]
    [InlineData("teacher_12@feutech.edu.ph", "Instructor")]
    [InlineData("instructor-3@feutech.edu.ph", "Instructor")]
    [InlineData("student37@fit.edu.ph", "Student")]
    [InlineData("student.4@fit.edu.ph", "Student")]
    public async Task Explicit_dummy_accounts_work_without_neon_or_a_real_mailbox(string email, string role)
    {
        var registered = Assert.IsType<OkObjectResult>(await _auth.Register(Registration(email)));
        Assert.False(JsonSerializer.SerializeToElement(registered.Value).GetProperty("requiresVerification").GetBoolean());
        var user = await _db.Users.SingleAsync(); Assert.True(user.IsEmailVerified); Assert.Null(user.NeonAuthId); Assert.Equal(role, user.Role);
        Assert.IsType<OkObjectResult>(await _auth.Login(new() { Email = email, Password = "Password123!", DeviceId = "test-pc" }));
        Assert.IsType<OkObjectResult>(await _auth.ForgotPassword(new() { Email = email }));
        var verified = Assert.IsType<OkObjectResult>(await _auth.VerifyResetCode(new() { Email = email, Code = "000000" }));
        var ticket = Assert.IsType<VerifyResetCodeResponseDto>(verified.Value).ResetToken;
        Assert.IsType<OkObjectResult>(await _auth.ResetPassword(new() { Email = email, NewPassword = "Changed123!", ResetToken = ticket }));
        Assert.Empty(_neon.Calls);
    }

    [Fact]
    public async Task An_existing_managed_teacher_identity_keeps_neon_login_and_reset_protection()
    {
        var user = await Seed("teacher1@feutech.edu.ph");
        _neon.Next = (route, _) => route switch
        {
            "sign-in/email" => Identity(user.Email),
            "email-otp/request-password-reset" => Success(),
            _ => new() { Status = 401, Code = "INVALID_OTP" }
        };
        Assert.IsType<OkObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Password123!", DeviceId = "pc-1" }));
        Assert.Contains(_neon.Calls, call => call.Route == "sign-in/email");
        Assert.IsType<OkObjectResult>(await _auth.ForgotPassword(new() { Email = user.Email }));
        Assert.Contains(_neon.Calls, call => call.Route == "email-otp/request-password-reset");
        Assert.Equal(401, Assert.IsType<ObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = "000000" })).StatusCode);
        Assert.Null(user.PasswordResetCodeHash);
        Assert.IsType<ConflictObjectResult>(await _auth.Register(Registration(user.Email)));
        Assert.Equal("neon-user", user.NeonAuthId);
    }

    [Theory]
    [InlineData("Production", "true")]
    [InlineData("Testing", "false")]
    public async Task Test_shortcut_requires_both_testing_mode_and_explicit_enablement(string mode, string enabled)
    {
        _config["Deployment:Mode"] = mode; _config["TestAccounts:Enabled"] = enabled;
        _neon.Next = (_, _) => Identity("teacher@feutech.edu.ph", verified: false);
        Assert.IsType<OkObjectResult>(await _auth.Register(Registration("teacher@feutech.edu.ph")));
        Assert.Empty(await _db.Users.ToListAsync()); Assert.Single(_neon.Calls);
    }

    private sealed class FakeNeon : INeonAuthService
    {
        public bool Enabled => true;
        public Func<string, JsonElement, NeonAuthReply> Next = (_, _) => throw new Exception("Unexpected managed auth request");
        public NeonAuthReply Session = new() { Status = 401 };
        public List<(string Route, JsonElement Body)> Calls { get; } = new();
        public Task<NeonAuthReply> PostAsync(string path, object body, string? cookie = null)
        {
            var json = JsonSerializer.SerializeToElement(body); Calls.Add((path, json)); return Task.FromResult(Next(path, json));
        }
        public Task<NeonAuthReply> GetSessionAsync(string cookie) => Task.FromResult(Session);
    }
}
