using System.Security.Claims;
using System.Text.Encodings.Web;
using AcademicSentinel.Server.Data;
using AcademicSentinel.Server.Hubs;
using AcademicSentinel.Server.Models;
using AcademicSentinel.Server.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class NetworkRecoveryTests
{
    [Fact]
    public async Task SignalR_reconnects_and_rejoins_after_the_server_socket_is_restarted()
    {
        await using var database = new SqliteConnection("Data Source=:memory:");
        await database.OpenAsync();
        await using (var seed = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(database).Options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Rooms.Add(new Room { Id = 1, InstructorId = 1, Status = "Active", IsMonitoringActive = true });
            seed.ExamSessions.Add(new ExamSession { Id = 1, RoomId = 1, Status = "Active", StartTime = DateTime.UtcNow });
            await seed.SaveChangesAsync();
        }

        WebApplication? host = await StartHost(database, "http://127.0.0.1:0");
        var address = host.Urls.Single();
        await using var client = new HubConnectionBuilder()
            .WithUrl(address + "/monitoringHub")
            .WithAutomaticReconnect(Enumerable.Repeat(TimeSpan.FromMilliseconds(250), 40).ToArray())
            .Build();
        var reconnecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejoined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Reconnecting += _ => { reconnecting.TrySetResult(); return Task.CompletedTask; };
        client.Reconnected += async _ =>
        {
            try { await client.InvokeAsync("JoinRoom", "1"); rejoined.TrySetResult(); }
            catch (Exception ex) { rejoined.TrySetException(ex); }
        };

        try
        {
            await client.StartAsync();
            await client.InvokeAsync("JoinRoom", "1");
            Assert.True(await client.InvokeAsync<bool>("GetMonitoringState", 1));
            await host.StopAsync(); await host.DisposeAsync(); host = null;
            await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            host = await StartHost(database, address);
            await rejoined.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HubConnectionState.Connected, client.State);
            Assert.True(await client.InvokeAsync<bool>("GetMonitoringState", 1));
            Assert.False(MonitoringHub._roomsWithDisconnectedInstructor.ContainsKey(1));
        }
        finally
        {
            await client.StopAsync();
            if (host != null) { await host.StopAsync(); await host.DisposeAsync(); }
            MonitoringHub._activeInstructorConnections.Clear();
            MonitoringHub._roomsWithDisconnectedInstructor.Clear();
        }
    }

    private static async Task<WebApplication> StartHost(SqliteConnection connection, string address)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(address);
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(connection));
        builder.Services.AddSingleton<DisconnectService>();
        builder.Services.AddSignalR();
        builder.Services.AddAuthentication("TestOnly").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("TestOnly", _ => { });
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization();
        app.MapHub<MonitoringHub>("/monitoringHub");
        await app.StartAsync();
        return app;
    }

    // This handler exists only in the test assembly and test host.
    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "Instructor"), new Claim(ClaimTypes.NameIdentifier, "1") }, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
