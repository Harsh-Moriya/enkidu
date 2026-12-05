namespace Enkidu.Contracts;

/// <summary>Version 1 of the service API. Every request carries <c>Authorization: Bearer &lt;token&gt;</c>.</summary>
public static class ApiV1
{
    public const int Version = 1;

    public const string Status = "/v1/status";

    public const string StopService = "/v1/service/stop";
}
