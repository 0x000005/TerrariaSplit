using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Terraria.Automation;

internal sealed class TerrariaAutomationContext
{
    private static readonly TimeSpan EscapePollInterval = TimeSpan.FromMilliseconds(25);

    private readonly string name;
    private bool escapeCancellationLogged;

    public string LastFailureDiagnostic { get; private set; } = string.Empty;
    public string? LastFailureStage { get; private set; }

    public TerrariaAutomationContext(string name)
    {
        this.name = name;
    }

    public TerrariaWindowController Window { get; } = new();
    public ModernMenuAutomation? ModernMenu { get; private set; }
    public TerrariaGameSession? Session { get; private set; }

    public Task<TerrariaMenuProfile> ResolveMenuProfileAsync(CancellationToken token) =>
        TerrariaMenuProfile.ResolveSessionAsync(Session ?? throw new InvalidOperationException("Terraria is not running."), token);

    public CancellationTokenSource LinkSessionCancellation(CancellationToken token) =>
        CancellationTokenSource.CreateLinkedTokenSource(token, Session?.Lifetime ?? CancellationToken.None);

    public async Task ConfigureModernMenuAsync(CancellationToken token)
    {
        ModernMenu?.Dispose();
        ModernMenu = new ModernMenuAutomation(new TerrariaMenuObserver(Session), new ModernMenuWindowInput(Window), DelayAsync);
        Window.WindowActivationDelayMilliseconds = 0;
        await ModernMenu.InitializeAsync(token);
    }

    public void EndModernMenu() { ModernMenu?.Dispose(); ModernMenu = null; }

    public void RecordFailure(string step, string detail) => Log(new AutomationStepResult(step, false, Detail: detail));

    public void ConfigureTiming(AutoCreateWorldSettings settings)
    {
        Window.WindowActivationDelayMilliseconds = settings.WindowActivationDelayMilliseconds;
        Window.ClickFocusDelayMilliseconds = settings.ClickFocusDelayMilliseconds;
        Window.InputPressDurationMilliseconds = settings.InputPressDurationMilliseconds;
    }

    public void BeginRun()
    {
        EndModernMenu();
        Session = TerrariaSessionManager.Shared.GetCurrent();
        Window.BindSession(Session);
        escapeCancellationLogged = false;
        LastFailureDiagnostic = string.Empty;
        LastFailureStage = null;
        ClearEscapeKeyState();
    }

    public bool TryActivate(out Size clientSize)
    {
        bool success = Window.TryActivate(out clientSize);
        LogActivationResult(success, clientSize);
        return success;
    }

    public bool TryActivate(out Size clientSize, int activationDelayMilliseconds)
    {
        bool success = Window.TryActivate(out clientSize, activationDelayMilliseconds);
        LogActivationResult(success, clientSize);
        return success;
    }

    private void LogActivationResult(bool success, Size clientSize)
    {
        Log(new AutomationStepResult(
            "activate Terraria window",
            success,
            ClientSize: clientSize,
            Detail: Window.LastCoordinateDiagnostic));
    }

    public async Task<bool> RunStepAsync(
        string step,
        Func<CancellationToken, Task<bool>> action,
        CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        using var scope = AppLog.BeginStep(step);
        AppLog.Debug("automation.step.start", new { name, step });
        try
        {
            ThrowIfCancellationRequested(cancellationToken);
            bool success = await action(cancellationToken);
            if (!success) LastFailureStage = step;
            AppLog.Debug("automation.step.end", new { name, step, success, elapsedMs = clock.Elapsed.TotalMilliseconds });
            return success;
        }
        catch (OperationCanceledException)
        {
            AppLog.Debug("automation.step.cancelled", new { name, step, elapsedMs = clock.Elapsed.TotalMilliseconds });
            throw;
        }
        catch (Exception ex)
        {
            ex.Data["AutomationStage"] = step;
            LastFailureStage = step;
            AppLog.Debug("automation.step.exception", new { name, step, error = ex.ToString() });
            throw;
        }
    }

    public Task<bool> ClickAsync(
        string step,
        Point point,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        return RunStepAsync(
            $"click {step}",
            ct => ClickOnceAsync(step, point, delay, ct),
            cancellationToken);
    }

    public Task<bool> ClickAsync(
        string step,
        TerrariaMenuGeometry geometry,
        Func<TerrariaMenuGeometry, Point> resolvePoint,
        TimeSpan delay,
        CancellationToken cancellationToken,
        bool skipPreClickDelay = false,
        MenuExpectation? completion = null,
        Func<CancellationToken, Task>? beforePress = null,
        TerrariaMenuTarget? button = null)
    {
        return RunStepAsync(
            $"click {step}",
            ct => ClickOnceAsync(step, geometry, resolvePoint, delay, ct, skipPreClickDelay, completion, beforePress, button),
            cancellationToken);
    }

    public async Task<bool> ClickOnceAsync(
        string step,
        Point point,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        ThrowIfCancellationRequested(cancellationToken);
        bool clicked = Window.TryClickClient(
            point.X,
            point.Y,
            out Size clientSize,
            out string failureDetail);
        Log(new AutomationStepResult(
            $"click {step}",
            clicked,
            point,
            clientSize,
            Detail: clicked ? Window.LastCoordinateDiagnostic : failureDetail));
        if (!clicked)
        {
            return false;
        }

        await DelayAsync(delay, cancellationToken);
        ThrowIfCancellationRequested(cancellationToken);
        return true;
    }

    public async Task<bool> ClickOnceAsync(
        string step,
        TerrariaMenuGeometry geometry,
        Func<TerrariaMenuGeometry, Point> resolvePoint,
        TimeSpan delay,
        CancellationToken cancellationToken,
        bool skipPreClickDelay = false,
        MenuExpectation? completion = null,
        Func<CancellationToken, Task>? beforePress = null,
        TerrariaMenuTarget? button = null)
    {
        ThrowIfCancellationRequested(cancellationToken);
        if (ModernMenu is { } modern)
        {
            await modern.ClickAsync(step, button ?? throw new InvalidOperationException($"Missing game button target for {step}."),
                completion ?? throw new InvalidOperationException($"Missing completion condition for {step}."), cancellationToken, beforePress);
            Log(new AutomationStepResult($"click {step}", true, Detail: Window.LastCoordinateDiagnostic));
            return true;
        }
        if (beforePress is not null) await beforePress(cancellationToken);
        bool clicked = Window.TryClickClient(
            currentClientSize => resolvePoint(TerrariaMenuGeometry.From(currentClientSize, geometry.Profile)),
            out Point point,
            out Size clientSize,
            out string failureDetail,
            skipPreClickDelay);
        Log(new AutomationStepResult(
            $"click {step}",
            clicked,
            point,
            clientSize,
            Detail: clicked ? Window.LastCoordinateDiagnostic : failureDetail));
        if (!clicked)
        {
            return false;
        }

        await DelayAsync(delay, cancellationToken);
        ThrowIfCancellationRequested(cancellationToken);
        return true;
    }

    public async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        ThrowIfCancellationRequested(cancellationToken);
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        DateTime deadline = DateTime.UtcNow + delay;
        while (true)
        {
            ThrowIfCancellationRequested(cancellationToken);
            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            TimeSpan interval = remaining < EscapePollInterval ? remaining : EscapePollInterval;
            await Task.Delay(interval, cancellationToken);
        }
    }

    public void ThrowIfCancellationRequested(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsEscapePressed())
        {
            return;
        }

        if (!escapeCancellationLogged)
        {
            escapeCancellationLogged = true;
            AppLog.ForSource().LogInformation($"{name} automation cancelled by Escape.");
        }

        throw new OperationCanceledException($"{name} automation cancelled by Escape.", cancellationToken);
    }

    private static bool IsEscapePressed()
    {
        short state = NativeMethods.GetAsyncKeyState((int)Keys.Escape);
        return (state & 0x8000) != 0 || (state & 0x0001) != 0;
    }

    private static void ClearEscapeKeyState()
    {
        _ = NativeMethods.GetAsyncKeyState((int)Keys.Escape);
    }

    private void Log(AutomationStepResult result)
    {
        if (!result.Success)
        {
            LastFailureDiagnostic = result.ToLogMessage();
            LastFailureStage = result.Step;
        }

        AppLog.ForSource().LogDebug(result.ToLogMessage());
    }
}
