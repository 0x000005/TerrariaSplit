using System.Drawing;
using System.Windows.Forms;

namespace TerrariaSplit.UI;

internal sealed partial class MainForm : Form
{
    private void RestartForApplicationUpdate(PreparedApplicationUpdate update)
    {
        try
        {
            ApplicationUpdateLauncher.Launch(update, Environment.ProcessId, AppContext.BaseDirectory);
            Close();
        }
        catch (Exception ex)
        {
            update.Discard();
            appLogger.LogError(ex, "Failed to start application update helper.");
            TerrariaSplit.UI.Wpf.Dialogs.ModernMessageDialog.Show(
                this,
                Localizer.Get("TerrariaSplit Update", settings),
                string.Format(Localizer.Get("Update failed: {0}", settings), ex.Message),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error,
                key => Localizer.Get(key, settings));
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.Style = OverlayWindowController.ComposeBorderlessStyle(parameters.Style);
            parameters.ExStyle |= WsExLayered;
            if (overlayShell.MouseClickThrough)
            {
                parameters.ExStyle |= WsExTransparent;
            }

            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        overlayShell.WindowController.ApplyWindowStyle(overlayShell.MouseClickThrough);
        InitializeOverlayWindows();
        modalWindows.ApplyWindowState();
        hotkeyShell.Register();

        Invalidate();
        QueueStatusOverlayRender();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (overlayShell.WindowsInitialized)
        {
            ApplyOverlayLayout(overlayShell.BoundsController.CurrentLayout);
        }

        runtimeServices?.WorldPoolFillService.UpdateSettings(settings);
        QueueStatusOverlayRender();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (IsHandleCreated)
        {
            QueueMainWindowForegroundGroupSync(Handle);
        }
    }

    private void QueueMainWindowForegroundGroupSync(IntPtr activatedHandle)
    {
        if (activatedHandle == IntPtr.Zero || !CanDispatchToUiThread())
        {
            return;
        }

        try
        {
            BeginInvoke(new Action(() =>
            {
                if (CanDispatchToUiThread())
                {
                    modalWindows.SyncMainWindowGroup(activatedHandle);
                }
            }));
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    protected override void OnInvalidated(InvalidateEventArgs e)
    {
        base.OnInvalidated(e);
        MarkStatusOverlayStaticContentDirty();
        QueueStatusOverlayRender();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        QueueStatusOverlayRender();
        NotifyStatusBoundsChanged();
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        QueueStatusOverlayRender();
        NotifyStatusBoundsChanged();
    }

    private void ShowSettingsSaveFailure(OperationResult result)
    {
        string message = string.IsNullOrWhiteSpace(result.Message)
            ? Localizer.Get("Failed to save settings.", settings)
            : result.Message;
        IntPtr handle = settingsShell.DialogWindowHandle;
        IWin32Window owner = handle != IntPtr.Zero
            ? new SettingsConfirmationOwner(handle) : this;
        TerrariaSplit.UI.Wpf.Dialogs.ModernMessageDialog.Show(owner,
            Localizer.Get("TerrariaSplit Settings", settings), message,
            MessageBoxButtons.OK, MessageBoxIcon.Warning, key => Localizer.Get(key, settings));
    }

    private void ShowHotkeyWarning(string message)
    {
        var dialog = new TerrariaSplit.UI.Wpf.Dialogs.ModernMessageDialog(
            Localizer.Get("Hotkey warning", settings),
            message,
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning,
            key => Localizer.Get(key, settings));
        dialog.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen;
        modalWindows.ShowWpfDialog(dialog);
    }

    private void UpdateContextMenu()
    {
        if (runtimeServices is null || contextMenu is null)
        {
            return;
        }

        contextMenuBuilder.Rebuild(
            contextMenu,
            settings,
            !IsRaceRoomActive,
            settingsShell.CanSwitchSettingsFile,
            settingsShell.CanSwitchRoute,
            !IsRaceModeActive,
            OpenStatistics,
            raceShell.OpenRaceEntryPoint,
            settingsShell.Open,
            ToggleCheats,
            settingsShell.SwitchSettingsFile,
            settingsShell.SwitchRoute,
            Close);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        windowShell.MarkClosing();
        DisposeRuntimeResources();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            windowShell.MarkClosing();
            DisposeRuntimeResources();
        }

        base.Dispose(disposing);
    }

    private void DisposeRuntimeResources()
    {
        if (runtimeResourcesDisposed)
        {
            return;
        }

        runtimeResourcesDisposed = true;
        runtimeBootstrapper.Cancel();
        startupCommandGate.Cancel();
        hotkeyShell.Dispose();
        rtssOverlayScheduler.Dispose();
        runtimeShell.Dispose();
        rtssOverlayPublisher.Dispose();
        runtimeServices?.Preparation.Dispose();
        runtimeServices?.AutomationShell.Dispose();
        runtimeServices?.SettingsShell.Dispose();
        runtimeServices?.RaceShell.Dispose();
        contextMenu?.Dispose();
        contextMenu = null;
        try
        {
            startupCore.StatusIconPreloadTask.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            appLogger.LogError(ex, "Status icon preload failed during shutdown.");
        }

        overlayShell.Dispose();
        runtimeBootstrapper.Dispose();
    }

    private void CloseAuxiliaryWindowsForExit()
    {
        runtimeServices?.SettingsShell.Dispose();
        CloseStatisticsWindow();
        runtimeServices?.RaceShell.CloseWindows();
    }

    private void CloseStatisticsWindow()
    {
        if (statisticsWindow is null)
        {
            return;
        }

        TerrariaSplit.UI.Wpf.Windows.StatisticsWindow window = statisticsWindow;
        statisticsWindow = null;
        window.Close();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        hotkeyShell.Unregister();
        base.OnHandleDestroyed(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!IsRuntimeReady)
        {
            runtimeBootstrapper.Cancel();
            startupCommandGate.Cancel();
            CloseAuxiliaryWindowsForExit();
            base.OnFormClosing(e);
            return;
        }

        WindowCloseAction closeAction = windowShell.RequestClose();
        if (closeAction == WindowCloseAction.AllowClose)
        {
            PersistOverlayWindowPosition();
            CloseAuxiliaryWindowsForExit();
            base.OnFormClosing(e);
            return;
        }

        if (closeAction == WindowCloseAction.CancelAlreadyPending)
        {
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        PersistOverlayWindowPosition();
        CloseAuxiliaryWindowsForExit();
        hotkeyShell.Unregister();
        BeginInvoke(new Action(async () =>
        {
            try
            {
                await automationShell.StopAsync();
                await worldPoolFillService.DisposeAsync();
                FinalizeRunBeforeExit();
                if (runtimeServices is { } services)
                    await services.RaceShell.DisposeAsync();
            }
            finally
            {
                windowShell.CompleteCloseFinalization();
                Close();
            }
        }));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (mainWindowModalInputRouter.TryRedirectFromMainInput())
        {
            return;
        }

        base.OnMouseDown(e);
        if (IsHandleCreated)
        {
            modalWindows.SyncMainWindowGroup(Handle);
        }

        if (e.Button == MouseButtons.Left &&
            !OverlayResizeHitTest.IsResizeZone(
                e.Location,
                ClientSize,
                ResizeBorder,
                OverlayResizeEdges.Left | OverlayResizeEdges.Top | OverlayResizeEdges.Right | OverlayResizeEdges.Bottom))
        {
            windowShell.BeginDrag(Cursor.Position);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (mainWindowModalInputRouter.HasModalWindow)
        {
            windowShell.CancelDrag();
            return;
        }

        base.OnMouseMove(e);
        if (!windowShell.TryMoveDrag(Cursor.Position, out Point delta))
        {
            return;
        }

        overlayShell.BoundsController.MoveBy(delta);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (mainWindowModalInputRouter.TryRedirectFromMainInput())
        {
            windowShell.CancelDrag();
            return;
        }

        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left)
        {
            if (windowShell.EndDrag())
            {
                PersistOverlayWindowPosition();
            }
        }

        if (e.Button == MouseButtons.Right && CanEditPracticeTimes)
        {
            TryOpenPracticeEdit(e.Location);
        }
    }

    private bool IsEditablePracticePoint(Point point)
    {
        if (!TryGetSplitRowAt(point, out int rowIndex, out Rectangle rowRect))
        {
            return false;
        }

        return SplitListLayout.IsCompletedTimeHit(settings, splitStatuses[rowIndex], rowRect, point);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        QueueStatusOverlayRender();
    }

    protected override void WndProc(ref Message m)
    {
        const int wmNcHitTest = 0x84;
        const int htTransparent = -1;
        const int htClient = 1;

        if (mainWindowModalInputRouter.TryHandleWindowMessage(ref m))
        {
            return;
        }

        if (hotkeyShell.TryGetAction(m, out HotkeyAction action))
        {
            if (HotkeyCommandMapper.TryMap(
                    action,
                    DateTime.UtcNow,
                    runtimeServices?.AutomationShell.IsCreateWorldRunning == true,
                    runtimeServices?.AutomationShell.IsEnterWorldRunning == true,
                    IsRaceModeActive,
                    IsRaceRoomActive,
                    out AppCommand command))
            {
                ExecuteAppCommand(command);
            }

            m.Result = IntPtr.Zero;
            return;
        }

        base.WndProc(ref m);

        if (overlayShell.MouseClickThrough && m.Msg == wmNcHitTest)
        {
            m.Result = (IntPtr)htTransparent;
            return;
        }

        if (m.Msg != wmNcHitTest || m.Result != (IntPtr)htClient)
        {
            return;
        }

        long lParam = m.LParam.ToInt64();
        int x = unchecked((short)(lParam & 0xFFFF));
        int y = unchecked((short)((lParam >> 16) & 0xFFFF));
        Point point = PointToClient(new Point(x, y));
        IntPtr? hit = OverlayResizeHitTest.Resolve(
            point,
            ClientSize,
            ResizeBorder,
            OverlayResizeEdges.Left | OverlayResizeEdges.Top | OverlayResizeEdges.Right | OverlayResizeEdges.Bottom);
        if (hit.HasValue)
        {
            m.Result = hit.Value;
        }
    }
}
