using System.Collections.Concurrent;
using System.Security.Claims;
using AcademicSentinel.Server.Controllers;
using AcademicSentinel.Server.Data;
using AcademicSentinel.Server.Hubs;
using AcademicSentinel.Server.Models;
using AcademicSentinel.Server.Services;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AcademicSentinel.Tests;

public sealed class HubTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private ServiceProvider _services = null!;
    private AppDbContext _db = null!;
    private readonly CaptureClients _clients = new();
    private DisconnectService _disconnect = null!;
    private DateTime _started;
    public async Task InitializeAsync()
    {
        foreach (var name in new[] { "_lastProcessTime", "_studentLocks" })
            ((System.Collections.IDictionary)typeof(DisconnectService).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!).Clear();
        MonitoringHub._activeStudentConnections.Clear();
        MonitoringHub._activeInstructorConnections.Clear();
        MonitoringHub._roomsWithDisconnectedInstructor.Clear();
        await _connection.OpenAsync();
        _services = new ServiceCollection().AddDbContext<AppDbContext>(o => o.UseSqlite(_connection)).BuildServiceProvider();
        _db = _services.GetRequiredService<AppDbContext>();
        await _db.Database.EnsureCreatedAsync();
        _disconnect = new(_services.GetRequiredService<IServiceScopeFactory>(), new CaptureHubContext(_clients), NullLogger<DisconnectService>.Instance);
        _started = DateTime.UtcNow.AddMinutes(-2);
        _db.Users.Add(new User { Id = 2, Email = "student@fit.edu.ph", IsEmailVerified = true, IsLoggedIn = true });
        _db.Rooms.Add(new Room { Id = 1, InstructorId = 1, Status = "Active", IsMonitoringActive = true });
        _db.ExamSessions.Add(new ExamSession { Id = 1, RoomId = 1, StartTime = _started, Status = "Active" });
        _db.SessionParticipants.Add(new SessionParticipant { Id = 1, RoomId = 1, StudentId = 2, JoinedAt = _started.AddSeconds(1) });
        await _db.SaveChangesAsync();
    }
    public async Task DisposeAsync()
    {
        MonitoringHub._activeStudentConnections.Clear(); MonitoringHub._activeInstructorConnections.Clear();
        MonitoringHub._roomsWithDisconnectedInstructor.Clear();
        await _services.DisposeAsync(); await _connection.DisposeAsync();
    }
    private MonitoringHub Hub(string role, int userId) => new(_db, _services.GetRequiredService<IServiceScopeFactory>(), NullLogger<MonitoringHub>.Instance, _disconnect)
    { Context = new TestCaller(role, userId), Clients = _clients };

    [Fact]
    public async Task Approval_and_safe_exit_emit_one_completion_and_no_disconnect_violation()
    {
        var instructor = Hub("Instructor", 1);
        await instructor.GrantLeave(1, 2);
        await instructor.GrantLeave(1, 2);
        var student = Hub("Student", 2);
        await student.NotifyStudentLeftSafely(1, 2);
        await student.NotifyStudentLeftSafely(1, 2);
        await _disconnect.HandleDisconnectAsync(2, 1, "test-graceful-exit");
        _db.ChangeTracker.Clear();
        var participant = await _db.SessionParticipants.SingleAsync();
        Assert.Equal("Completed", participant.ConnectionStatus); Assert.False(participant.IsCurrentlyActive);
        Assert.Equal(1, _clients.Events.Count(e => e.Name == "StudentLeftSession"));
        Assert.Equal(1, await _db.MonitoringEvents.CountAsync(e => e.EventType == "LEAVE_GRANTED"));
        Assert.False(await _db.MonitoringEvents.AnyAsync(e => e.EventType == "STUDENT_DISCONNECTED"));
    }

    [Fact]
    public async Task Other_instructor_cannot_approve_an_exit()
    {
        await Hub("Instructor", 99).GrantLeave(1, 2);
        Assert.Empty(_clients.Events);
        Assert.Empty(await _db.MonitoringEvents.ToListAsync());
    }

    [Fact]
    public async Task Student_drop_releases_login_and_requires_approval_once()
    {
        await _disconnect.HandleDisconnectAsync(2, 1, "simulated connection loss");
        await _disconnect.HandleDisconnectAsync(2, 1, "duplicate disconnect callback");
        _db.ChangeTracker.Clear();
        var participant = await _db.SessionParticipants.SingleAsync();
        Assert.Equal("Disconnected", participant.ConnectionStatus);
        Assert.Equal("Pending", participant.JoinApprovalStatus);
        Assert.False((await _db.Users.SingleAsync()).IsLoggedIn);
        Assert.Equal(1, await _db.MonitoringEvents.CountAsync(e => e.EventType == "STUDENT_DISCONNECTED"));
    }

    [Fact]
    public async Task Unapproved_student_exit_does_not_complete_the_participant()
    {
        await Hub("Student", 2).NotifyStudentLeftSafely(1, 2);
        Assert.Equal("Connected", (await _db.SessionParticipants.SingleAsync()).ConnectionStatus);
        Assert.Empty(_clients.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Empty_session_is_preserved_only_with_a_fresh_instructor(bool fresh)
    {
        _db.SessionParticipants.RemoveRange(_db.SessionParticipants); await _db.SaveChangesAsync();
        MonitoringHub._activeInstructorConnections["teacher"] = new() { RoomId = 1, LastBeat = DateTime.UtcNow.AddSeconds(fresh ? 0 : -30) };
        var controller = new RoomsController(_db, new CaptureHubContext(_clients), NullLogger<RoomsController>.Instance);
        var method = typeof(RoomsController).GetMethod("GetLatestSessionStateAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var state = await (Task<RoomsController.LatestSessionState>)method.Invoke(controller, new object[] { 1 })!;
        Assert.Equal(fresh, state.CanStudentsJoin);
    }

    [Fact]
    public async Task Instructor_drop_and_reconnect_update_presence_without_ending_the_session()
    {
        await _disconnect.HandleInstructorDisconnectAsync(1);
        await _disconnect.HandleInstructorDisconnectAsync(1);
        Assert.True(MonitoringHub._roomsWithDisconnectedInstructor.ContainsKey(1));
        Assert.Equal(1, _clients.Events.Count(e => e.Name == "TeacherDisconnected"));
        var teacher = Hub("Instructor", 1); teacher.Groups = new TestGroups();
        await teacher.JoinRoom("1");
        Assert.False(MonitoringHub._roomsWithDisconnectedInstructor.ContainsKey(1));
        Assert.Equal(1, _clients.Events.Count(e => e.Name == "TeacherReconnected"));
        Assert.Equal("Active", (await _db.ExamSessions.SingleAsync()).Status);
    }

    [Theory]
    [InlineData(false, false, 1, false)]
    [InlineData(true, false, 1, false)]
    [InlineData(false, true, 1, false)]
    [InlineData(false, false, 2, true)]
    public async Task Hardware_state_round_trips_and_persists_monitor_count(bool vm, bool remote, int monitors, bool multiple)
    {
        await Hub("Student", 2).UpdateHardwareState(1, 2, vm, remote, monitors);
        Assert.Equal(multiple, (await _db.SessionParticipants.SingleAsync()).HasMultipleMonitors);
        var update = Assert.Single(_clients.Events, e => e.Name == "ReceiveHardwareStateUpdate");
        Assert.Equal(new object?[] { 2, vm, remote, multiple }, update.Args);
    }

    private sealed class TestCaller(string role, int id) : HubCallerContext
    {
        public override string ConnectionId => "test-connection-" + id;
        public override string? UserIdentifier => id.ToString();
        public override ClaimsPrincipal User { get; } = new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.NameIdentifier, id.ToString()) }, "test"));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }
    private sealed class TestGroups : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class CaptureHubContext(CaptureClients clients) : IHubContext<MonitoringHub>
    { public IHubClients Clients => clients; public IGroupManager Groups { get; } = new TestGroups(); }
    private sealed class CaptureClients : IHubCallerClients, IHubClients, IClientProxy
    {
        public ConcurrentQueue<(string Name, object?[] Args)> Events { get; } = new();
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) { Events.Enqueue((method, args)); return Task.CompletedTask; }
        public IClientProxy All => this; public IClientProxy Caller => this; public IClientProxy Others => this;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Client(string connectionId) => this;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => this;
        public IClientProxy Group(string groupName) => this;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => this;
        public IClientProxy OthersInGroup(string groupName) => this;
        public IClientProxy User(string userId) => this;
        public IClientProxy Users(IReadOnlyList<string> userIds) => this;
    }
}
