using System.Diagnostics;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Infrastructure;
using static TerrariaSplit.Terraria.Automation.AutomationRetryPolicy;

namespace TerrariaSplit.Terraria.Automation;

internal readonly record struct MenuKeyboard(bool Ready, string? Text, int? MaximumLength);

/// <summary>One bounded attempt covers positioning, hover, down, release and the observed game result.</summary>
internal abstract class ObservedMenuSession<T>(Func<TimeSpan, CancellationToken, Task> delay) where T : class
{
    protected abstract T Read();
    protected abstract string Detail(T sample);
    protected abstract void RequireForeground();
    protected abstract bool Mouse(bool down);
    protected abstract MenuKeyboard Keyboard(T sample);
    protected abstract Task ClearTextAsync(CancellationToken token);
    protected abstract Task SendBatchAsync(string batch, string expected, CancellationToken token);
    protected virtual bool RetryTornRead => false;

    public async Task<T> WaitAsync(string step, Func<T, bool> completed, CancellationToken token,
        TimeSpan? timeout = null, TimeSpan? interval = null)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan limit = timeout ?? StepTimeout;
        string detail = "No live menu sample.";
        try
        {
            while (clock.Elapsed < limit)
            {
                token.ThrowIfCancellationRequested();
                RequireForeground();
                try
                {
                    T sample = Read();
                    detail = Detail(sample);
                    if (completed(sample)) return sample;
                }
                catch (InvalidDataException ex) when (RetryTornRead) { detail = ex.Message; }
                await delay(interval ?? PollInterval, token).ConfigureAwait(false);
            }
            throw new TimeoutException($"{step}: expected state was not reached within {limit.TotalSeconds:F1}s. {detail}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ex.Data["AutomationStage"] ??= step;
            throw;
        }
    }

    protected sealed class PositionException(string message) : InvalidOperationException(message);

    protected async Task RevealSaveAsync(string target, Func<T, SaveListScroll?> locate,
        Func<T, Task> positionList, Func<T, bool> hoveringList, Action<int> wheel, CancellationToken token)
    {
        SaveListScroll? previous = null;
        var stationary = Stopwatch.StartNew();
        for (int step = 0; step < 1024; step++)
        {
            SaveListScroll? observed = null;
            T menu = await WaitAsync("locate " + target, s => (observed = locate(s)).HasValue,
                token, ListTimeout).ConfigureAwait(false);
            SaveListScroll scroll = observed!.Value;
            if (scroll.Direction == 0) return;
            if (previous != scroll) stationary.Restart();
            else if (stationary.Elapsed >= ListTimeout)
                throw new TimeoutException($"The save list stopped moving while locating {target}.");
            previous = scroll;
            await positionList(menu).ConfigureAwait(false);
            await WaitAsync("save list wheel hover", hoveringList, token, ListTimeout).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            RequireForeground();
            wheel(scroll.Direction);
            await delay(TimeSpan.FromMilliseconds(40), token).ConfigureAwait(false);
        }
        throw new TimeoutException("The exact save entry could not be scrolled into its verified live viewport.");
    }

    protected async Task ClickObservedAsync(string step, TimeSpan budget, CancellationToken token,
        Func<T, bool> sourceReady, Func<T, bool> hasResult, Func<T, bool> locate,
        Func<T, Task> position, Func<T, bool> hover, Func<T, bool> downAcknowledged,
        bool skipIfSatisfied, bool retryUnchanged, Func<T, Task>? validate = null,
        TimeSpan? resultTimeout = null)
    {
        bool dispatched = false;
        bool attempted = false;
        for (int attempt = 1; ; attempt++)
        {
            var clock = Stopwatch.StartNew();
            string stage = $"{step} / attempt {attempt}/{MaxAttempts}";
            Task<T> Wait(string phase, Func<T, bool> predicate, TimeSpan? timeout = null) =>
                WaitAsync(stage + " / " + phase, predicate, token, timeout ?? budget - clock.Elapsed);
            bool done = false;
            bool BeforePress(T sample, Func<T, bool> check)
            {
                // A previous result can arrive between any two observations, even on the same page.
                done = (skipIfSatisfied || attempted) && hasResult(sample);
                return done || sourceReady(sample) && check(sample);
            }

            try
            {
                // Navigation, submissions and final creation are never replayed after a successful dispatch.
                if (dispatched && !retryUnchanged)
                {
                    await Wait("prior result confirmation", hasResult).ConfigureAwait(false);
                    return;
                }
                T layout = await Wait("button layout", s => BeforePress(s, locate)).ConfigureAwait(false);
                if (done) return;
                await position(layout).ConfigureAwait(false);
                T before = await Wait("hover acknowledgement", s => BeforePress(s, hover)).ConfigureAwait(false);
                if (done) return;
                if (validate is not null) await validate(before).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                RequireForeground();
                if (clock.Elapsed >= budget) throw new TimeoutException(stage + ": attempt budget exhausted before mouse down.");
                try
                {
                    attempted = true;
                    if (!Mouse(true)) throw new PositionException(stage + ": mouse down failed.");
                    dispatched = true;
                    await Wait("mouse-down acknowledgement", downAcknowledged).ConfigureAwait(false);
                }
                finally
                {
                    for (int release = 1; !Mouse(false); release++)
                    {
                        if (release == MaxAttempts)
                            throw new InvalidOperationException(stage + ": mouse release failed after three attempts.");
                        await Task.Delay(Delay, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                await Wait("result and release", hasResult, resultTimeout).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when ((ex is TimeoutException or PositionException) && attempt < MaxAttempts)
            {
                AppLog.Event(LogLevel.Debug, "MenuAutomation", "click.retry", new { step, attempt, error = ex.Message });
                await delay(Delay, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ex.Data["AutomationStage"] ??= stage;
                throw;
            }
        }
    }

    protected virtual int TextBatchLimit(string text) => 64; // Leave headroom in Terraria.Main's 100-character input queue.

    public async Task EnterTextAsync(string text, CancellationToken token)
    {
        int batchLimit = TextBatchLimit(text);
        if (text.Length > 16 * 1024) throw new InvalidDataException("Text exceeds the verified menu-read limit.");
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsControl(text[i])) throw new InvalidDataException("Text input contains a control character.");
            if (char.IsSurrogatePair(text, i)) { i++; continue; }
            if (char.IsSurrogate(text[i])) throw new InvalidDataException("Text input contains an invalid Unicode surrogate.");
        }
        T before = await WaitAsync("keyboard ready", s => Keyboard(s).Ready, token).ConfigureAwait(false);
        MenuKeyboard keyboard = Keyboard(before);
        if (keyboard.MaximumLength is { } maximum && text.Length > maximum)
            throw new InvalidDataException($"Text input exceeds Terraria's input limit: length={text.Length}; maximum={maximum}.");
        if (keyboard.Text == text) return;
        if (!string.IsNullOrEmpty(keyboard.Text)) await ClearTextAsync(token).ConfigureAwait(false);
        for (int offset = 0; offset < text.Length;)
        {
            int length = Math.Min(batchLimit, text.Length - offset);
            if (char.IsHighSurrogate(text[offset + length - 1])) length--;
            string prefix = text[..offset];
            await WaitAsync("text batch ready", s => Keyboard(s) is { Ready: true } k && k.Text == prefix, token).ConfigureAwait(false);
            string batch = text.Substring(offset, length);
            offset += length;
            string expected = text[..offset];
            token.ThrowIfCancellationRequested();
            await SendBatchAsync(batch, expected, token).ConfigureAwait(false);
            await WaitAsync($"text acknowledged {offset}/{text.Length}", s =>
            {
                string? actual = Keyboard(s).Text;
                if (actual is not null && !expected.StartsWith(actual, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Text input mismatch at {offset}/{text.Length}; typing stopped.");
                return actual == expected;
            }, token).ConfigureAwait(false);
        }
        await WaitAsync("text input complete", s => Keyboard(s) is { Ready: true } k && k.Text == text, token).ConfigureAwait(false);
    }
}
