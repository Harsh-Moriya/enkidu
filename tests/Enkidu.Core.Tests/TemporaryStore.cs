using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Tests;

/// <summary>A migrated database in a temporary home, with the event log and store over it.</summary>
internal sealed class TemporaryStore : IDisposable
{
    private readonly TemporaryHome _home = new();

    public TemporaryStore()
    {
        HomeBootstrap.Run(_home.Paths);
        Database = new Database(_home.Paths.DatabaseFile);
        Database.Migrate();
        Events = new EventLog(Database, TimeProvider.System);
        Conversations = new ConversationStore(Database, Events, TimeProvider.System);
    }

    public Database Database { get; }

    public EventLog Events { get; }

    public ConversationStore Conversations { get; }

    public static T Data<T>(ConversationEvent entry) => entry.Data.Deserialize<T>(JsonSerializerOptions.Web)!;

    public void Dispose()
    {
        Database.Dispose();
        _home.Dispose();
    }
}
