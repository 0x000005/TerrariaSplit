namespace TerrariaSplit.Tests;

internal static class AtomicSaveTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("atomic save retries transient commits using the same flushed file", TestSuite.Flow, RetryJourney);
        yield return TestCase.Sync("atomic save preserves the original on permanent errors and permits a later save", TestSuite.Flow, FailureJourney);
    }

    private static void RetryJourney()
    {
        using var directory = new TestDirectory();
        foreach (int error in new[] { 32, 33, 1175 })
        {
            string path = directory.Combine(error + ".json");
            File.WriteAllText(path, "old");
            string? originalTemporaryPath = null;
            int attempts = 0;
            var delays = new List<TimeSpan>();
            JsonFileStore.WriteTextAtomically(path, "new", (temporary, target) =>
            {
                attempts++;
                originalTemporaryPath ??= temporary;
                Check.Equal(originalTemporaryPath, temporary);
                Check.Equal("new", File.ReadAllText(temporary));
                Check.Equal("old", File.ReadAllText(target));
                if (attempts < 4) throw NativeFailure(error);
                File.Move(temporary, target, overwrite: true);
            }, delays.Add);
            Check.Equal(4, attempts);
            Check.Sequence(new[] { 50d, 100d, 200d }, delays.Select(delay => delay.TotalMilliseconds));
            Check.Equal("new", File.ReadAllText(path));
            Check.Equal(0, Directory.GetFiles(directory.Path, "*.tmp").Length);
        }
    }

    private static void FailureJourney()
    {
        using var directory = new TestDirectory();
        string path = directory.Combine("data.json");
        File.WriteAllText(path, "old");
        foreach (int error in new[] { 1175, 32, 33, 5, 112, 1176, 1177 })
        {
            int attempts = 0;
            IOException failure = Check.Throws<IOException>(() => JsonFileStore.WriteTextAtomically(path, "unsaved",
                (_, _) => { attempts++; throw NativeFailure(error); }, _ => { }));
            Check.Equal(error, failure.HResult & 0xffff);
            Check.Equal(error is 1175 or 32 or 33 ? 4 : 1, attempts);
            Check.Equal("old", File.ReadAllText(path));
            Check.Equal(0, Directory.GetFiles(directory.Path, "*.tmp").Length);
        }
        JsonFileStore.WriteTextAtomically(path, "recovered");
        Check.Equal("recovered", File.ReadAllText(path));
    }

    private static IOException NativeFailure(int error) => new("Injected Windows file error.", unchecked((int)0x80070000) | error);
}
