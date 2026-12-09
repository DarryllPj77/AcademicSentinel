Academic Sentinel 1.1.0 adds update notifications for teachers and students.

- Checks for published app updates at startup and every 30 minutes.
- Adds a version label and Check for updates button to login and both dashboards.
- Shows the new version, release notes, and a Download update button.
- Defers update notices while a student exam or instructor monitoring window is open.
- Keeps login and exams usable when offline or when the update service is unavailable.

First installation: extract the entire Windows ZIP and run AcademicSentinel.exe.
The .NET runtime is included. This package connects to the Academic Sentinel cloud test server.

Upgrading from 1.0.0: download this release manually once. Older copies do not
contain the update checker. Future releases can notify you from inside the app.

To replace an older copy, finish the session, sign out, close Academic Sentinel,
and extract the new ZIP into a new folder. Preserve server.json if using a custom
server. Accounts, courses, and archives remain on the shared server.
