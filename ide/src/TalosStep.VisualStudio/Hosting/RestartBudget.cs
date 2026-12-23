using System;
using System.Collections.Generic;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Allows a limited number of restarts in a sliding time window.</summary>
internal sealed class RestartBudget(TimeProvider clock)
{
    public const int Limit = 3;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly Queue<DateTimeOffset> restarts = new();

    public bool TryTake()
    {
        DateTimeOffset now = clock.GetUtcNow();
        while (restarts.TryPeek(out DateTimeOffset oldest) && now - oldest >= Window)
        {
            restarts.Dequeue();
        }

        if (restarts.Count == Limit)
        {
            return false;
        }

        restarts.Enqueue(now);
        return true;
    }

    public void Reset() => restarts.Clear();
}
