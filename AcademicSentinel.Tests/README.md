# Academic Sentinel verification

Run from the repository root on Windows with the .NET 10 SDK:

```powershell
dotnet build AcademicSentinel.slnx
dotnet test AcademicSentinel.Tests/AcademicSentinel.Tests.csproj --no-build
dotnet list AcademicSentinel.slnx package --vulnerable --include-transitive
```

The automated suite uses isolated, in-memory SQLite databases and captured email. It does not modify the configured PostgreSQL database or send email. The network-recovery test runs the real monitoring hub on a temporary loopback HTTP port, restarts that listener, and verifies SignalR reconnects and rejoins the room.

Coverage includes:

- Server-assigned registration roles, existing-account protection, verification before login, expired codes, retry limits, resend cooldown, and unavailable email delivery.
- Password reset through a captured code, hashed and single-use reset tokens, token expiry, and rejection of the old password after a reset.
- Repeated leave approval and safe-exit acknowledgements producing one completion; unauthorized approvals and unapproved exits being rejected.
- Empty-session preservation while the instructor is connected, student disconnect audit and login-lock release, instructor reconnect, and hardware-state persistence/broadcasts.
- Rapid Ctrl+C and Ctrl+V messages using either Control key, including events shorter than a polling interval.

The Windows client retains its existing disabled nullable-analysis setting; its reference declarations match that setting. The WPF framework supplies the UI Automation references.

## Local application check

```powershell
dotnet run --project AcademicSentinel.Server/AcademicSentinel.Server.csproj --launch-profile http --no-build
```

In another terminal:

```powershell
dotnet run --project AcademicSentinel.Client/AcademicSentinel.Client.csproj --no-build
```

The server uses the configured PostgreSQL database and applies pending migrations at startup. Existing verified accounts can sign in. Registration cannot replace an existing account's name, password, or role. New instructor accounts require a verified `@feutech.edu.ph` address; new `@fit.edu.ph` and `@gmail.com` accounts receive the Student role.

`NeonAuthTests` and `NeonAuthTransportTests` cover managed verification, teacher/student roles, stable application IDs, encrypted sessions, session revocation, cookie rotation after password changes, single-device locks, encrypted single-use reset continuations, protection against unsupported profile-email changes, sanitized errors, and request cookie isolation. They also cover the explicit testing-only dummy allowlist and its public reset code. Transport tests use captured HTTP responses; they do not prove inbox delivery. The owned Gmail-alias smoke test confirmed real Neon email receipt, verification, password login, session validation, password change and logout separately.

For the shared Render configuration and dummy-account controls, see `DEPLOYMENT.md`. Local development without `NeonAuth:BaseUrl` retains the SMTP fallback using server user secrets. Real SMTP credentials and Neon management keys are never shipped in the client.

## Physical-device checks

The hardware tests validate authenticated state updates and persistence using supplied VM, remote-session, and monitor-count flags. They do not prove detection inside an actual VM, an actual remote desktop session, or after physically adding/removing a display. Those scenarios require the corresponding environment. The keyboard tests exercise the actual hook's message-processing path; a manual browser/clipboard session remains useful for checking OS-specific integration.
