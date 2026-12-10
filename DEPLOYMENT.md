# Academic Sentinel test deployment

The test stack uses Render Free (one .NET server), Neon Free (PostgreSQL),
and Cloudinary (images). The Windows WPF client runs on each test computer.

## Current test deployment

- Server: <https://academic-sentinel-testing.onrender.com>
- Health: <https://academic-sentinel-testing.onrender.com/healthz>
- Render dashboard: <https://dashboard.render.com/web/srv-dcclqiu8bjmc7381qlog>
- Neon project: `academic-sentinel-testing` (`small-dawn-05979027`).
- Deployed server commit: `aebe6e05ba0a05332734cd41fd32f4d38cc1058f`.
- Windows installer: `artifacts/AcademicSentinel-Setup.exe` (generated,
  ignored by Git). Run once, then use the Desktop/Start-menu shortcut.
- Portable alternative: `artifacts/AcademicSentinel-Windows-x64.zip`.
  Extract the whole ZIP once and run `Academic Sentinel.exe` at its root.
- Local account instructions:
  `%LOCALAPPDATA%\AcademicSentinel\Deployment\TEST-ACCOUNTS.txt`.
  This private file is separate from the distributable package.

Initial server verification on December 9, 2026: Release solution build (zero warnings/errors),
46 automated tests, 13 PostgreSQL migrations, authenticated instructor and
two-student API access, rejection of anonymous access and student course
creation, authenticated WebSocket broadcast through Render, Cloudinary image
upload to the isolated test folder, and retrieval of the public image.
The ZIP includes the .NET runtime and contains no deployment secrets or
test-account passwords. Testing on physically separate computers remains
the next user acceptance check.

## Branch and Render service

The repository's default branch is `master`. Completed deployment and client
fixes are approved for that branch. The root `render.yaml` selects `master`, the Free instance in Singapore,
the server Dockerfile, `/healthz`, and manual deployments. The database is
external; the Blueprint does not create a Render database.

For the existing service, set Settings > Build & Deploy > Branch to `master`
(or sync its Blueprint from `master`), then choose Manual Deploy > Deploy latest
commit. Auto-deploy remains disabled. Pushing to GitHub alone does not deploy
the server. A deployment does not copy local database accounts; that remains
a separate data migration task.

1. Sign in to Render and create a Blueprint from this repository and branch.
2. Supply `DATABASE_URL` from the Neon test project and `CLOUDINARY_URL` from
   Cloudinary as secret environment values. Never put them in Git or chat.
3. Let the Blueprint generate `JWT_KEY`. Keep `JWT_ISSUER`, `JWT_AUDIENCE`,
   and `Cloudinary__Folder` as specified in `render.yaml`.
4. Deploy and wait for the logs to show successful database migrations and
   Cloudinary image storage. Copy the actual HTTPS URL from the service page.
5. Check `<server-url>/healthz` for `{"status":"ok"}`. This endpoint becomes
   available only after startup migrations have succeeded.

The new Neon project is `academic-sentinel-testing`, in Singapore, with
database `academicsentinel` on its `testing` branch. It starts with fresh
test data; existing local users and courses are not copied. PostgreSQL URI
connections validate the server certificate and require channel binding.

Render restarts can interrupt a live session. Keep a single server instance:
monitoring state is partly process-local. Use Free for demonstrations and
testing, and measure performance with your expected student count before
using this for real exams. Free plan usage quotas still apply.

## Accounts and email

Use separate instructor and student test accounts on different computers.
The shared testing deployment uses Neon Auth (managed Better Auth) over HTTPS,
with the built-in shared sender `auth@mail.myneon.app`. No SMTP password or
custom domain is needed for this testing setup. Set `NeonAuth__BaseUrl` and
`NeonAuth__Origin` to the values in `render.yaml`, or sync the Blueprint.
Neon Auth is enabled on database `academicsentinel`, branch `testing`. Email
sign-up and password login are enabled; verification is required using OTP
codes; automatic sign-in after verification is disabled; password resets revoke
all Neon sessions. The allowed origin is the public Render URL.

Real registrations require an inbox verification code. Teacher roles derive
from verified `@feutech.edu.ph` addresses; students use `@fit.edu.ph` or Gmail.
Neon manages credentials; the application retains its numeric user IDs, roles,
course ownership, single-device locks and JWT/SignalR contracts. Each managed
JWT request checks its encrypted Neon session; revocation and password reset
invalidate old bridge tokens. A password change refreshes this device's token.
Neon currently disables self-service login-email changes on this managed
project. The server rejects those changes without altering the login identity;
profile names and images remain editable. Installed 1.2.0/1.2.1 clients can
register and log in, but should update before changing their password.

For legacy cloud identities, a first successful old-password check starts Neon
sign-up and sends a verification code; no session is issued until verified.
Existing IDs and roles are preserved. An 8-character minimum applies in Neon;
legacy users with shorter passwords can register the same email with a longer
password and verify ownership. Local-only accounts are not copied automatically.

Dummy identities are a deliberate testing exception: `Deployment__Mode=Testing`
and `TestAccounts__Enabled=true` must both be configured. Reserved teacher and
student names work without adding each address to a list:

- `teacher@feutech.edu.ph` or `instructor@feutech.edu.ph`, optionally followed
  by numbers before `@`, with an optional `.`, `_`, or `-` before the numbers
  (for example `teacher1@feutech.edu.ph` and `teacher_12@feutech.edu.ph`).
- `student@fit.edu.ph`, with the same optional numeric suffix
  (for example `student37@fit.edu.ph` and `student-2@fit.edu.ph`).

Gmail and other names still require Neon verification. Existing linked Neon
identities always retain managed login/reset protection, even if their names
match a dummy pattern. A pending Neon signup without an application profile
can be registered again through the dummy flow; no Neon identity is deleted.

The optional `TestAccounts__AllowedEmails` list preserves additional explicit
fixtures. See `render.yaml` for those addresses. Existing examples include
`teacher@feutech.edu.ph`, `student@fit.edu.ph`, `student1@fit.edu.ph`,
`student2@fit.edu.ph` and the original three `.cloudtest` accounts. They use the
existing BCrypt account flow, need no inbox, and use public reset code `000000`
with expiry and attempt limits. Addresses outside the naming rules and optional
explicit list are not auto-approved.
They cannot change their login email. Disable this exception for real use.

Neon's shared sender is intended for development/testing; institutional filters
or Gmail may flag it. Use a dedicated provider before production. On Render,
Data Protection keys are ephemeral: a server replacement can require users to
sign in again or restart an in-progress password reset. Keys and protected
sessions are never distributed in the Windows installer. Never commit passwords.

## Windows test package

After the public URL is verified, run from PowerShell in the repo:

```powershell
.\scripts\Publish-TestClient.ps1 -ServerUrl 'https://academic-sentinel-testing.onrender.com'
```

Send `artifacts/AcademicSentinel-Setup.exe` to each Windows x64 test computer.
Run it once, then launch Academic Sentinel from its Desktop/Start-menu shortcut.
The installer includes .NET. The computers need internet
access, and the instructor and students must select the same course/session.
The server can keep running while the original development computer is off.

For a raw development build, `server.json` beside the executable selects the server without recompiling:

```json
{"ServerUrl":"https://academic-sentinel-testing.onrender.com"}
```

`ACADEMIC_SENTINEL_SERVER_URL` overrides that file. Without either setting,
local development continues to use `https://localhost:7123`. To run a local
source build against the cloud, copy `AcademicSentinel.Client/server.example.json`
to `AcademicSentinel.Client/server.json` and set the deployed URL. That local
configuration file is ignored by Git.

Installed and packaged portable copies save the server selection in
`server.json` in the installation root, outside the versioned `current`
directory. On first launch the packaged server selection is copied there if
no saved selection exists. Updates preserve that file. To change a managed
copy's server, edit the root `server.json` or use the environment override.

## Test checklist

- Check health, instructor login, and student login from the published app.
- Create a test course, enroll the student, and join the same session.
- Start monitoring; confirm attendance and live events reach the instructor.
- Temporarily disconnect a student, reconnect, and verify session recovery.
- Upload an image; restart the server after ending the session and confirm
  the course, archive, and Cloudinary image still load.
- Sign out on each computer before reusing an account on another device.

Cloudinary uploads use `academicsentinel-testing`, separate from the legacy
`academicsentinel` folder. Local configuration and deployment secrets remain
outside commits. The previously embedded Cloudinary key should be rotated
in Cloudinary because removing it from the current file does not remove Git
history; update Render's secret afterward.

## Direct desktop updates (1.2.0 and later)

Starting with client **1.1.0**, login and both dashboards show the installed
version and a **Check for updates** button. The app checks on startup and
every 30 minutes. Network failures retry after five minutes and never block
authentication or an assessment. Notifications wait while a student exam or
instructor monitoring window is open, and appear when the user returns to an
active login/dashboard window. **Later** dismisses that version for the current
run; users can reopen it with a manual check.

The app reads `academic-sentinel-update.json` from this repository's latest
published GitHub release. This is a public release asset, avoiding per-client
GitHub API rate limits and any dependency on the Render server waking up.
Only the exact project's HTTPS release download links are accepted. The
manifest records both the portable ZIP and full update package's SHA-256
checksums. Velopack 1.2.161 handles installation and restart. The app downloads
the full package internally, verifies SHA-256 after download and again before
installation, and checks that its ID, version, filename, and feed checksum
match the published manifest. Feed and package URLs are pinned to one exact
release. No GitHub credentials are shipped to users.

Users choose **Update now** to download with progress, then **Restart and
install**. The app releases its server login, exits normally, and lets the
native updater replace the versioned files and restart it. Users sign in again
afterward. **Cancel download** leaves the running version unchanged. Installation
is blocked during sessions and while another instance of the same installed
app is running; it also blocks session entry during the installation handoff.
Users return to their dashboard/login screen before installing.

**One-time upgrade:** the original 1.0.0 and 1.1.0 copies do not contain a
direct installer. Run **AcademicSentinel-Setup.exe from release 1.2.0 once**,
then use the installed shortcut. The 1.2.0 portable ZIP also supports direct
updates when its root launcher, `current`, and updater files stay together.
Raw `dotnet run` builds offer the bootstrap installer instead of attempting
to replace a developer checkout. Publish announcements are tied to desktop
releases, not every Git commit or backend deployment.

For each future client update:

1. Increase `<Version>` in `AcademicSentinel.Client.csproj`, using
   `major.minor.patch`. Write release notes in `release-notes/`.
2. Build and test, then commit and push the feature/deployment branch. Keep
   local `appsettings.json`, private account files, and secrets out of Git.
3. Create and review a draft release with the GitHub CLI already signed in:

   ```powershell
   .\scripts\Publish-ClientRelease.ps1 -ReleaseNotesFile '.\release-notes\client-v1.2.0.md'
   ```

   This packages the configured server URL, .NET runtime, and new version,
   restores the pinned local `vpk` tool, creates a Windows x64 installer,
   self-updating portable ZIP, full `.nupkg`, `releases.win.json` feed, and
   checksum manifest, and uploads them to a draft `client-vVERSION`
   release targeting the exact pushed commit. Existing releases are never
   overwritten. Replace the notes path with the new version's notes.
4. Publish the reviewed release in GitHub and mark it as latest. For a release
   already reviewed before running the command, append `-Publish` to publish
   it immediately. Draft releases do not notify clients.
5. Managed copies receive the notification and use **Update now → Restart
   and install**. They do not download/extract a ZIP themselves. Server-side
   accounts and course data persist, as does the saved server selection.

The release command refuses `main`/`master` and checks that the client source
and publishing scripts are committed and match the remote branch. Publishing
the desktop client does not require merging the branch or redeploying Render.

Verified for 1.2.0: 90 automated tests, including cancellation, corrupted and
tampered packages, downgrade rejection, session deferral, login release before
handoff, duplicate installations, and persistent settings. A separate isolated
copy was upgraded through the real UI/native updater from 1.1.99 to 1.2.0;
file replacement, app restart, and preserved root settings were confirmed.
