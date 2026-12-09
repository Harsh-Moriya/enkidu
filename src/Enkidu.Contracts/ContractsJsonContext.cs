using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enkidu.Contracts;

/// <summary>How the API's bodies are written and read, shared by the service and its clients.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ServiceStatus))]
[JsonSerializable(typeof(CreateConversationRequest))]
[JsonSerializable(typeof(Conversation))]
[JsonSerializable(typeof(PostMessageRequest))]
[JsonSerializable(typeof(PostMessageResponse))]
[JsonSerializable(typeof(ConversationEvent))]
[JsonSerializable(typeof(MessageData))]
[JsonSerializable(typeof(MessageDeltaData))]
[JsonSerializable(typeof(TurnData))]
[JsonSerializable(typeof(ToolStartedData))]
[JsonSerializable(typeof(ToolCompletedData))]
[JsonSerializable(typeof(TurnCompletedData))]
[JsonSerializable(typeof(ApprovalRequestedData))]
[JsonSerializable(typeof(ApprovalResolvedData))]
[JsonSerializable(typeof(AnswerApprovalRequest))]
[JsonSerializable(typeof(ConversationList))]
[JsonSerializable(typeof(ConversationDetail))]
[JsonSerializable(typeof(ConversationSummary))]
[JsonSerializable(typeof(UpdateConversationRequest))]
[JsonSerializable(typeof(ModelList))]
[JsonSerializable(typeof(SkillList))]
[JsonSerializable(typeof(CustomToolList))]
[JsonSerializable(typeof(McpServerList))]
[JsonSerializable(typeof(AgentList))]
[JsonSerializable(typeof(SpaceList))]
[JsonSerializable(typeof(DefinitionChange))]
[JsonSerializable(typeof(DefinitionResult))]
[JsonSerializable(typeof(UsageReport))]
[JsonSerializable(typeof(ContextCompactedData))]
[JsonSerializable(typeof(HandOffStartedData))]
[JsonSerializable(typeof(CompactResult))]
public sealed partial class ContractsJsonContext : JsonSerializerContext;
