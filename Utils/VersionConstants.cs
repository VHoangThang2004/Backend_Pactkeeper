namespace GameInventoryApi.Utils;

public static class VersionConstants
{
    public const string HeaderName = "X-Client-Version";
    public const string ErrorCodeUpdateRequired = "client_update_required";

    public static class Statuses
    {
        public const string UpToDate = "UP_TO_DATE";
        public const string UpdateAvailable = "UPDATE_AVAILABLE";
        public const string UpdateRequired = "UPDATE_REQUIRED";
        public const string InvalidClientVersion = "INVALID_CLIENT_VERSION";
    }
}
