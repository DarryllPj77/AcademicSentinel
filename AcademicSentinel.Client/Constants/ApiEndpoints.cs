namespace AcademicSentinel.Client.Constants
{
    public static class ApiEndpoints
    {
        // ========================================================
        // MAIN SERVER URL
        // ========================================================
        // Environment override, then server.json beside the executable, then localhost.
        public static readonly string BaseUrl = ServerConfiguration.LoadBaseUrl();

        // ========================================================
        // AUTHENTICATION
        // ========================================================
        public static readonly string AuthRegister = $"{BaseUrl}/api/auth/register";
        public static readonly string AuthLogin = $"{BaseUrl}/api/auth/login";
        public static readonly string AuthLogout = $"{BaseUrl}/api/auth/logout";
        public static readonly string AuthProfile = $"{BaseUrl}/api/auth/profile";
        public static readonly string AuthChangePassword = $"{BaseUrl}/api/auth/change-password";

        // ========================================================
        // EMAIL VERIFICATION (registration)
        // ========================================================
        // These endpoints are called sequentially right after Register
        // returns 200. The user enters the 6-digit code that arrived
        // in their institutional inbox; the account is unusable for
        // login until verify-email-code returns success.
        public static readonly string AuthVerifyEmailCode = $"{BaseUrl}/api/auth/verify-email-code";
        public static readonly string AuthResendVerificationCode = $"{BaseUrl}/api/auth/resend-verification-code";

        // ========================================================
        // PASSWORD RESET
        // ========================================================
        public static readonly string AuthForgotPassword = $"{BaseUrl}/api/auth/forgot-password";
        public static readonly string AuthVerifyResetCode = $"{BaseUrl}/api/auth/verify-reset-code";
        public static readonly string AuthResetPassword = $"{BaseUrl}/api/auth/reset-password";

        // ========================================================
        // OTHER
        // ========================================================
        public static readonly string Rooms = $"{BaseUrl}/api/rooms";

        // Past Sessions Trash — soft-deletes a session archive.
        // Server keeps the row until ArchiveCleanupService purges
        // it after the configured retention window (15 or 30 days).
        // Format: append the sessionId to this prefix.
        public static readonly string RoomsSessionDeletePrefix = $"{BaseUrl}/api/rooms/sessions";

        // Bulk soft-delete. POST a {ids: int[]} body; server replies
        // with {softDeleted: int[], skipped: [{id, reason}]} so the
        // client can remove exactly the rows that actually trashed.
        public static readonly string RoomsSessionsBulkDelete = $"{BaseUrl}/api/rooms/sessions/bulk-delete";

        // Restore a trashed session (clears DeletedAt). Append the
        // sessionId to this prefix and POST with no body.
        public static readonly string RoomsSessionRestorePrefix = $"{BaseUrl}/api/rooms/sessions";  // + /{sessionId}/restore

        // Bulk-restore a batch of trashed sessions. POST a
        // {ids: int[]} body; server replies with
        // {processed: int[], skipped: [{id, reason}]}.
        public static readonly string RoomsSessionsBulkRestore = $"{BaseUrl}/api/rooms/sessions/bulk-restore";

        // Bulk-purge (permanent delete now) a batch of trashed
        // sessions, bypassing the retention window. Only rows
        // already in Trash are accepted server-side.
        public static readonly string RoomsSessionsBulkPurge = $"{BaseUrl}/api/rooms/sessions/bulk-purge";

        // Lists trashed sessions for a room. Append "/{roomId}/trash".
        public static readonly string RoomsTrashPrefix = $"{BaseUrl}/api/rooms";  // + /{roomId}/trash
    }
}
