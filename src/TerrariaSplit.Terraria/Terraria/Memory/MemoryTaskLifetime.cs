namespace TerrariaSplit.Terraria.Memory;

internal static class MemoryTaskLifetime
{
    public static void Observe(Task? task)
    {
        if (task is null) return;
        _ = task.ContinueWith(completed => { _ = completed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
