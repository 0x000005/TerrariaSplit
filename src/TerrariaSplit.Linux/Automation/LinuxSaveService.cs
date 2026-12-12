using TerrariaSplit.Configuration;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux.Automation;

public sealed class LinuxSaveService
{
    private readonly GameSaveFiles files;
    private readonly SemaphoreSlim mutationGate = new(1, 1);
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

    public async Task<SaveOperationResult> PrepareAsync(bool preserveExistingSaves, CancellationToken cancellationToken = default)
    {
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => files.Prepare(preserveExistingSaves, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { mutationGate.Release(); }
    }

    public async Task<SaveOperationResult> InstallPracticeAsync(
        PracticeWorldSlot slot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(slot);
        // Settings are mutable; do not let a UI edit change an in-flight installation.
        var snapshot = new PracticeWorldSlot { Name = slot.Name, PlayerFilePath = slot.PlayerFilePath, WorldFilePath = slot.WorldFilePath };
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => files.Install(snapshot, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { mutationGate.Release(); }
    }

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
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => lease.Install(files, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { mutationGate.Release(); }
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
