# Academic Sentinel test deployment

The test stack uses Render Free (one .NET server), Neon Free (PostgreSQL),
and Cloudinary (images). The Windows WPF client runs on each test computer.

## Current test deployment

- Server: <https://academic-sentinel-testing.onrender.com>
- Health: <https://academic-sentinel-testing.onrender.com/healthz>
- Render dashboard: <https://dashboard.render.com/web/srv-dcclqiu8bjmc7381qlog>
- Neon project: `academic-sentinel-testing` (`small-dawn-05979027`).
- Deployed server commit: `aebe6e05ba0a05332734cd41fd32f4d38cc1058f`.
- Windows package: `artifacts/AcademicSentinel-Windows-x64.zip` (generated,
  ignored by Git). Extract the whole ZIP before launching the executable.
- Local account instructions:
  `%LOCALAPPDATA%\AcademicSentinel\Deployment\TEST-ACCOUNTS.txt`.
  This private file is separate from the distributable package.

Verified on December 9, 2026: Release solution build (zero warnings/errors),
46 automated tests, 13 PostgreSQL migrations, authenticated instructor and
two-student API access, rejection of anonymous access and student course
creation, authenticated WebSocket broadcast through Render, Cloudinary image
upload to the isolated test folder, and retrieval of the public image.
The ZIP includes the .NET runtime and contains no deployment secrets or
test-account passwords. Testing on physically separate computers remains
the next user acceptance check.

## Branch and Render service

Use `codex/deploy-render-neon`. Do not merge into or deploy `master`/`main`.
The root `render.yaml` selects that branch, the Free instance in Singapore,
the server Dockerfile, `/healthz`, and manual deployments. The database is
external; the Blueprint does not create a Render database.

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
Registration verification and password reset still require email delivery.
Render Free blocks SMTP ports 25, 465, and 587, so the existing SMTP sender
cannot deliver mail there. This deployment does not disable verification or
expose codes. Use separately provisioned test accounts until an HTTPS email
provider is configured. Never commit account passwords.

## Windows test package

After the public URL is verified, run from PowerShell in the repo:

```powershell
.\scripts\Publish-TestClient.ps1 -ServerUrl 'https://academic-sentinel-testing.onrender.com'
```

Send `artifacts/AcademicSentinel-Windows-x64.zip` to each Windows x64 test
computer. Extract the entire folder to a writable location and run
`AcademicSentinel.exe`. The package includes .NET. The computers need internet
access, and the instructor and students must select the same course/session.
The server can keep running while the original development computer is off.

`server.json` beside the executable selects the server without recompiling:

```json
{"ServerUrl":"https://academic-sentinel-testing.onrender.com"}
```

`ACADEMIC_SENTINEL_SERVER_URL` overrides that file. Without either setting,
local development continues to use `https://localhost:7123`. To run a local
source build against the cloud, copy `AcademicSentinel.Client/server.example.json`
to `AcademicSentinel.Client/server.json` and set the deployed URL. That local
configuration file is ignored by Git.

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

## Desktop update notifications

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
manifest records the Windows ZIP's SHA-256 checksum. Downloads open in the
user's browser; the app never silently installs or restarts during a session.

The original 1.0.0 ZIP predates the checker. **Users must manually install
1.1.0 once** to receive future notifications. Publish announcements are tied to
desktop releases, not every Git commit or backend deployment.

For each future client update:

1. Increase `<Version>` in `AcademicSentinel.Client.csproj`, using
   `major.minor.patch`. Write release notes in `release-notes/`.
2. Build and test, then commit and push the feature/deployment branch. Keep
   local `appsettings.json`, private account files, and secrets out of Git.
3. Create and review a draft release with the GitHub CLI already signed in:

   ```powershell
   .\scripts\Publish-ClientRelease.ps1 -ReleaseNotesFile '.\release-notes\client-v1.1.0.md'
   ```

   This packages the configured server URL, .NET runtime, and new version,
   creates a checksum manifest, and uploads both to a draft `client-vVERSION`
   release targeting the exact pushed commit. Existing releases are never
   overwritten. Replace the notes path with the new version's notes.
4. Publish the reviewed release in GitHub and mark it as latest. For a release
   already reviewed before running the command, append `-Publish` to publish
   it immediately. Draft releases do not notify clients.
5. Users choose **Download update**, finish their session, sign out, close the
   old app, and extract the new ZIP into a new folder. Preserve `server.json`
   when using a custom server. Server-side accounts and course data persist.

The release command refuses `main`/`master` and checks that the client source
and publishing scripts are committed and match the remote branch. Publishing
the desktop client does not require merging the branch or redeploying Render.
