namespace Enkidu.Core.Tasks;

/// <summary>
/// Does the tasks that name it, in their folder, in place of Enkidu's own agents. It is code outside Enkidu's confinement.
/// </summary>
public interface ITaskRunner
{
    /// <summary>What a task names it by: lowercase letters, digits and single hyphens.</summary>
    string Name { get; }

    /// <summary>What the web app calls it.</summary>
    string Title { get; }

    /// <summary>One or two sentences that tell a model when to choose it and what it does.</summary>
    string Description { get; }

    /// <summary>The model the turn of a run is recorded under, as <c>provider:model</c>.</summary>
    string ModelName { get; }

    /// <summary>Does the task, writing what it does into the run's chat, and completes the turn with its answer.</summary>
    /// <param name="task">The task, whose folder is there.</param>
    /// <param name="conversationId">The run's chat.</param>
    /// <param name="turnId">The turn that holds the task's prompt, already started.</param>
    /// <param name="budgetUsd">The most the run may spend; null for no limit.</param>
    /// <param name="hold">How long a question put to the user may wait for an answer.</param>
    /// <exception cref="Models.ModelException">The task could not be done; the turn fails with what it says.</exception>
    Task RunAsync(
        TaskDefinition task, Guid conversationId, Guid turnId, double? budgetUsd, TimeSpan hold, CancellationToken cancellationToken);
}
