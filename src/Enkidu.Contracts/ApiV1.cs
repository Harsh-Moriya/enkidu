namespace Enkidu.Contracts;

/// <summary>Version 1 of the service API. Every request carries <c>Authorization: Bearer &lt;token&gt;</c>.</summary>
public static class ApiV1
{
    public const int Version = 1;

    public const string Status = "/v1/status";

    public const string StopService = "/v1/service/stop";

    public const string Conversations = "/v1/conversations";

    public const string MessagesRoute = Conversations + "/{conversationId:guid}/messages";

    /// <summary>A server-sent event stream. <c>Last-Event-ID</c>, or else <c>?after=</c>, names the last event already seen.</summary>
    public const string EventsRoute = Conversations + "/{conversationId:guid}/events";

    public static string Messages(Guid conversationId) => $"{Conversations}/{conversationId}/messages";

    public static string Events(Guid conversationId) => $"{Conversations}/{conversationId}/events";
}
