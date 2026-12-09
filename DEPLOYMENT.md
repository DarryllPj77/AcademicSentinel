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
