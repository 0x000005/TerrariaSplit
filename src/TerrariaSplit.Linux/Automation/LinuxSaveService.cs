using TerrariaSplit.Configuration;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux.Automation;

public sealed class LinuxSaveService
{
    private readonly GameSaveFiles files;
    private readonly Func<int, bool>? canModifySavesAtMainMenu;
    private readonly Action? validateBoundSession;

    public LinuxSaveService(string saveRoot, Func<int, bool>? canModifySavesAtMainMenu = null)
        : this(saveRoot, canModifySavesAtMainMenu, () => { }) { }

    internal LinuxSaveService(string saveRoot, Func<int, bool>? canModifySavesAtMainMenu, Action validateBoundSession,
        Action? validateRollbackRoot = null)
    {
        this.canModifySavesAtMainMenu = canModifySavesAtMainMenu;
        this.validateBoundSession = validateBoundSession;
        files = new(saveRoot, validateBoundSession, EnsureSaveMutationSafe, validateRollbackRoot);
    }

    public string SaveRoot => files.SaveRoot;
    public string PlayersDirectory => files.PlayersDirectory;
    public string WorldsDirectory => files.WorldsDirectory;
    public string BackupDirectory => files.BackupDirectory;
    public SaveInventory ReadInventory() => files.ReadInventory();

    public Task<SaveOperationResult> PrepareAsync(bool preserveExistingSaves, CancellationToken cancellationToken = default) =>
        files.PrepareAsync(preserveExistingSaves, cancellationToken);

    public Task<SaveOperationResult> InstallPracticeAsync(PracticeWorldSlot slot, CancellationToken cancellationToken = default) =>
        files.InstallPracticeAsync(slot, cancellationToken);

    public Task<SaveOperationResult> InstallPracticeAsync(
        PracticeWorldSettings settings,
        int slotIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (slotIndex < 0 || slotIndex >= PracticeWorldSettings.SlotCount || slotIndex >= settings.Slots.Count)
            return Task.FromResult(new SaveOperationResult(false, "The practice slot index must be between 0 and 9."));
        return InstallPracticeAsync(settings.Slots[slotIndex], cancellationToken);
    }

    public async Task<SaveOperationResult> InstallPooledWorldAsync(
        PooledWorldLease lease,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (!lease.IsActive) return new(false, "The pooled world lease has already been released.");
        return await files.RunExclusiveAsync(() => lease.Install(files, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private void EnsureSaveMutationSafe()
    {
        // A bound client must still exist and expose the same directories even if it
        // disappeared from process enumeration after the session was opened.
        validateBoundSession?.Invoke();
        if (!OperatingSystem.IsLinux()) return;
        foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                bool isNativeClient;
                try { isNativeClient = LinuxTerrariaLocator.IsNativeClientProcess(process); }
                catch (InvalidOperationException) { continue; }
                if (isNativeClient)
                {
                    if (canModifySavesAtMainMenu?.Invoke(process.Id) == true) continue;
                    throw new IOException("Close Terraria before changing saves, or wait until the native game session confirms a safe main menu.");
                }
            }
        }
    }
}
