namespace CIS.Messaging.RabbitMQ;

/// <summary>Admits the oldest runnable delivery without letting a busy key reserve another worker.</summary>
/// <remarks>There is one serial native ingress per subscription. The prefetch bound covers waiting keys,
/// active handlers and their Core-admitted buffers even across a native connection generation change.</remarks>
internal sealed class RabbitMqOrderedDispatch(int concurrency, int prefetch,
    Func<MessageEnvelope, string> selectKey)
{
    private readonly SemaphoreSlim capacity = new(prefetch, prefetch);
    private readonly HashSet<string> active = new(StringComparer.Ordinal);
    private readonly LinkedList<Waiter> waiting = [];

    /// <summary>Counts both the old and recovered channel against the subscription prefetch cap.</summary>
    internal Task ReserveAsync() => capacity.WaitAsync();

    /// <summary>Assigns the admitted delivery a position before handing the borrowed body back to RabbitMQ.</summary>
    internal Task Enter(MessageEnvelope envelope, out string key)
    {
        key = RabbitMqText.Text(selectKey(envelope), "orderingKey", 256);
        var turn = new Waiter(key);
        lock (waiting)
        {
            waiting.AddLast(turn);
            AdmitNext();
        }
        return turn.Ready.Task;
    }

    /// <summary>Returns the worker and the prefetch slot once, after the entire dispatch has settled.</summary>
    internal void Exit(string? key)
    {
        if (key is not null)
        {
            lock (waiting)
            {
                active.Remove(key);
                AdmitNext();
            }
        }
        capacity.Release();
    }

    // One arrival or one completion opens at most one new runnable turn. Scan at most prefetch items.
    private void AdmitNext()
    {
        if (active.Count < concurrency)
        {
            for (var node = waiting.First; node is not null; node = node.Next)
            {
                if (active.Add(node.Value.Key))
                {
                    waiting.Remove(node);
                    node.Value.Ready.SetResult();
                    return;
                }
            }
        }
    }

    private sealed class Waiter(string key)
    {
        internal string Key { get; } = key;
        internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
