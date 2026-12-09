using AcademicSentinel.Server.Controllers;
using AcademicSentinel.Server.Data;
using AcademicSentinel.Server.DTOs;
using AcademicSentinel.Server.Models;
using AcademicSentinel.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using System.IO;

namespace AcademicSentinel.Tests;

public sealed class AuthTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private AppDbContext _db = null!;
    private readonly CaptureMail _mail = new();
    private AuthController _auth = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "test-only-signing-key-at-least-32-bytes-long",
            ["Jwt:Issuer"] = "tests", ["Jwt:Audience"] = "tests"
        }).Build();
        _auth = new(_db, config, _mail, NullLogger<AuthController>.Instance);
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }

    private static UserRegisterDto Registration(string email = "case@fit.edu.ph") =>
        new() { FullName = "Test Account", Email = email, Password = "Original123!", Role = "Instructor" };

    private async Task<User> Seed(string email = "case@fit.edu.ph", bool verified = true)
    {
        var user = new User { Email = email, FullName = "Original", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Original123!"), IsEmailVerified = verified };
        _db.Users.Add(user); await _db.SaveChangesAsync(); return user;
    }

    [Theory]
    [InlineData("CASE@FIT.EDU.PH", "Student")]
    [InlineData("case@feutech.edu.ph", "Instructor")]
    [InlineData("case@gmail.com", "Student")]
    public async Task Registration_requires_code_and_derives_role(string email, string expectedRole)
    {
        Assert.IsType<OkObjectResult>(await _auth.Register(Registration(email)));
        var user = await _db.Users.SingleAsync();
        Assert.Equal(expectedRole, user.Role);
        Assert.False(user.IsEmailVerified);
        Assert.NotNull(_mail.VerificationCode);
        Assert.NotEqual(_mail.VerificationCode, user.EmailVerificationCodeHash);
        Assert.True(BCrypt.Net.BCrypt.Verify(_mail.VerificationCode, user.EmailVerificationCodeHash));
        var denied = Assert.IsType<ObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Original123!" }));
        Assert.Equal(403, denied.StatusCode);
        Assert.False(user.IsLoggedIn);
        Assert.IsType<OkObjectResult>(await _auth.VerifyEmailCode(new() { Email = user.Email, Code = _mail.VerificationCode! }));
        Assert.IsType<OkObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Original123!", DeviceId = "tests" }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Re_registration_never_changes_existing_credentials(bool verified)
    {
        var user = await Seed(verified: verified);
        var originalHash = user.PasswordHash;
        var request = Registration(); request.Password = "Attacker123!"; request.FullName = "Replacement";
        Assert.IsType<ConflictObjectResult>(await _auth.Register(request));
        Assert.Equal(originalHash, user.PasswordHash);
        Assert.Equal("Original", user.FullName);
        Assert.Equal("Student", user.Role);
        Assert.Equal(verified, user.IsEmailVerified);
        Assert.Null(_mail.VerificationCode);
    }

    [Fact]
    public async Task Gmail_registration_cannot_overwrite_a_legacy_account()
    {
        var user = await Seed("case@gmail.com"); var originalHash = user.PasswordHash;
        Assert.IsType<ConflictObjectResult>(await _auth.Register(Registration(user.Email)));
        Assert.Equal(originalHash, user.PasswordHash);
        Assert.Null(_mail.VerificationCode);
    }

    [Fact]
    public async Task Missing_email_configuration_fails_closed_without_creating_an_account()
    {
        _mail.IsConfigured = false;
        Assert.Equal(503, Assert.IsType<ObjectResult>(await _auth.Register(Registration())).StatusCode);
        Assert.Empty(await _db.Users.ToListAsync());
        Assert.Equal(503, Assert.IsType<ObjectResult>(await _auth.ForgotPassword(new() { Email = "unknown@fit.edu.ph" })).StatusCode);
    }

    [Fact]
    public async Task Failed_registration_delivery_does_not_leave_an_unusable_account()
    {
        _mail.Fail = true;
        Assert.Equal(503, Assert.IsType<ObjectResult>(await _auth.Register(Registration())).StatusCode);
        Assert.Empty(await _db.Users.ToListAsync());
    }

    [Fact]
    public async Task Verification_code_expires_and_cannot_be_replayed()
    {
        await _auth.Register(Registration()); var user = await _db.Users.SingleAsync(); var code = _mail.VerificationCode!;
        user.EmailVerificationExpiresAt = DateTime.UtcNow.AddSeconds(-1); await _db.SaveChangesAsync();
        Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyEmailCode(new() { Email = user.Email, Code = code }));
        Assert.False(user.IsEmailVerified);
        user.LastVerificationCodeSentAt = DateTime.UtcNow.AddMinutes(-1); await _db.SaveChangesAsync();
        await _auth.ResendVerificationCode(new() { Email = user.Email }); code = _mail.VerificationCode!;
        Assert.IsType<OkObjectResult>(await _auth.VerifyEmailCode(new() { Email = user.Email, Code = code }));
        Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyEmailCode(new() { Email = user.Email, Code = code }));
    }

    [Fact]
    public async Task Reset_requires_correct_code_and_consumes_hashed_token_once()
    {
        var user = await Seed(); user.IsLoggedIn = true; user.CurrentDeviceId = "previous-device"; await _db.SaveChangesAsync();
        Assert.IsType<OkObjectResult>(await _auth.ForgotPassword(new() { Email = user.Email }));
        Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = "wrong" }));
        var verified = Assert.IsType<OkObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = _mail.ResetCode! }));
        var token = Assert.IsType<VerifyResetCodeResponseDto>(verified.Value).ResetToken;
        Assert.NotEqual(token, user.PasswordResetToken);
        Assert.IsType<UnauthorizedObjectResult>(await _auth.ResetPassword(new() { Email = user.Email, ResetToken = "invalid", NewPassword = "Changed123!" }));
        var request = new ResetPasswordRequestDto { Email = user.Email, ResetToken = token, NewPassword = "Changed123!" };
        Assert.IsType<OkObjectResult>(await _auth.ResetPassword(request));
        Assert.IsType<UnauthorizedObjectResult>(await _auth.ResetPassword(request));
        await _db.Entry(user).ReloadAsync();
        Assert.True(BCrypt.Net.BCrypt.Verify("Changed123!", user.PasswordHash));
        Assert.Null(user.PasswordResetToken); Assert.False(user.IsLoggedIn); Assert.Null(user.CurrentDeviceId);
        Assert.IsType<UnauthorizedObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Original123!" }));
        Assert.IsType<OkObjectResult>(await _auth.Login(new() { Email = user.Email, Password = "Changed123!" }));
    }

    [Fact]
    public async Task Unknown_reset_account_receives_the_same_generic_response()
    {
        await Seed();
        var known = Assert.IsType<OkObjectResult>(await _auth.ForgotPassword(new() { Email = "case@fit.edu.ph" }));
        var unknown = Assert.IsType<OkObjectResult>(await _auth.ForgotPassword(new() { Email = "unknown@fit.edu.ph" }));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(known.Value), System.Text.Json.JsonSerializer.Serialize(unknown.Value));
        Assert.Equal(1, _mail.ResetCount);
        await _auth.ForgotPassword(new() { Email = "case@fit.edu.ph" });
        Assert.Equal(1, _mail.ResetCount);
    }

    [Fact]
    public async Task Verification_attempt_limit_locks_even_the_correct_code_until_resend()
    {
        await _auth.Register(Registration()); var code = _mail.VerificationCode!;
        for (int i = 0; i < 5; i++)
            Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyEmailCode(new() { Email = "case@fit.edu.ph", Code = "wrong" }));
        Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyEmailCode(new() { Email = "case@fit.edu.ph", Code = code }));
        var user = await _db.Users.SingleAsync();
        Assert.False(user.IsEmailVerified); Assert.Null(user.EmailVerificationCodeHash);
    }

    [Fact]
    public async Task Expired_reset_codes_and_tokens_cannot_change_the_password()
    {
        var user = await Seed(); var originalHash = user.PasswordHash;
        await _auth.ForgotPassword(new() { Email = user.Email });
        user.PasswordResetCodeExpiresAt = DateTime.UtcNow.AddSeconds(-1); await _db.SaveChangesAsync();
        Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = _mail.ResetCode! }));
        user.LastResetCodeSentAt = DateTime.UtcNow.AddMinutes(-1); await _db.SaveChangesAsync();
        await _auth.ForgotPassword(new() { Email = user.Email });
        var verified = Assert.IsType<OkObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = _mail.ResetCode! }));
        var token = Assert.IsType<VerifyResetCodeResponseDto>(verified.Value).ResetToken;
        user.PasswordResetTokenExpiresAt = DateTime.UtcNow.AddSeconds(-1); await _db.SaveChangesAsync();
        Assert.IsType<UnauthorizedObjectResult>(await _auth.ResetPassword(new() { Email = user.Email, ResetToken = token, NewPassword = "Changed123!" }));
        Assert.Equal(originalHash, (await _db.Users.AsNoTracking().SingleAsync()).PasswordHash);
    }

    [Fact]
    public async Task Reset_attempt_limit_does_not_issue_a_token()
    {
        var user = await Seed(); await _auth.ForgotPassword(new() { Email = user.Email });
        for (int i = 0; i < 5; i++)
            Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = "wrong" }));
        Assert.IsType<UnauthorizedObjectResult>(await _auth.VerifyResetCode(new() { Email = user.Email, Code = _mail.ResetCode! }));
        Assert.Null(user.PasswordResetToken);
    }

    internal sealed class CaptureMail : IEmailSender
    {
        public bool IsConfigured { get; set; } = true;
        public bool Fail { get; set; }
        public string? VerificationCode { get; private set; }
        public string? ResetCode { get; private set; }
        public int ResetCount { get; private set; }
        public Task SendEmailVerificationCodeAsync(string email, string code)
        { if (Fail) throw new IOException("Simulated SMTP failure"); VerificationCode = code; return Task.CompletedTask; }
        public Task SendPasswordResetCodeAsync(string email, string fullName, string code)
        { if (Fail) throw new IOException("Simulated SMTP failure"); ResetCode = code; ResetCount++; return Task.CompletedTask; }
    }
}
