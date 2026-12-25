using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VoiceLite.Models;

namespace VoiceLite.Services
{
    public class TextInjector : IDisposable
    {
        // Disposal tracking - volatile so worker threads see the latest value.
        private volatile bool _disposed = false;

        // Timing constants (in milliseconds)
        private const int CLIPBOARD_READY_DELAY_MS = 20;       // Wait for clipboard to be ready across applications
        public const int CLIPBOARD_AUTO_CLEAR_DELAY_MS = 2000; // Delay before auto-clearing transcription from clipboard (auto-paste flow)
        public const int CLIPBOARD_MANUAL_PASTE_HOLD_MS = 30000; // Longer hold for manual-paste flow — clinician needs time to click into target field
        private const int KEYS_UP_WAIT_MS = 10000;               // How long a finished dictation waits for held keys before it is only copied
        private const int KEY_MODIFIER_DELAY_MS = 5;            // Delay for modifier keys (Ctrl)
        private const int KEY_RELEASE_DELAY_MS = 2;             // Delay after releasing keys

        private readonly Settings settings;

        // Semaphore to prevent multiple concurrent clipboard operations.
        // If a timeout occurs, subsequent calls wait rather than spawning unlimited threads.
        private readonly SemaphoreSlim _clipboardSemaphore = new SemaphoreSlim(1, 1);

        public TextInjector(Settings settings)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public void InjectText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
#if DEBUG
                ErrorLogger.LogMessage("InjectText called with empty text");
#endif
                return;
            }

            // Capture the foreground window where the user expects text to land.
            // For long transcriptions the user may switch focus during processing — we restore it before pasting.
            IntPtr capturedHandle = GetForegroundWindow();
            ErrorLogger.LogWarning($"InjectText: {text.Length} chars, window={capturedHandle}");

            try
            {
                InjectViaClipboard(text, capturedHandle);
#if DEBUG
                ErrorLogger.LogMessage($"Text injected via clipboard ({text.Length} chars)");
#endif
            }
            catch (Exception ex)
            {
                ErrorLogger.LogError("TextInjector.InjectText", ex);
                throw new InvalidOperationException($"Failed to inject text: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// The window the dictation belongs to, or Zero when there is none to protect: nothing in front,
        /// VoiceLite itself, or a piece of Windows (taskbar, desktop, Start, Alt-Tab).
        /// </summary>
        public static IntPtr CaptureTargetWindow()
        {
            IntPtr hWnd = GetForegroundWindow();
            return IsOwnWindow(hWnd) || IsShellClass(ClassOf(hWnd)) ? IntPtr.Zero : hWnd;
        }

        /// <summary>
        /// TryInjectText, once Ctrl/Alt/Shift/Win and the hotkey are up: a key still held turns our
        /// Ctrl+V into another shortcut. Returns false (nothing typed) if they stay down. Waits
        /// without blocking the calling thread.
        /// </summary>
        public async Task<bool> TryInjectTextAsync(string text, IntPtr targetWindow, int hotkeyVirtualKey)
        {
            // Two tries: someone typing can press Shift between the wait and our keystroke. A refused
            // try has sent no key, and the target window is checked again.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!await WaitUntilAsync(() => !AnyKeyHeld(hotkeyVirtualKey), KEYS_UP_WAIT_MS))
                {
                    ErrorLogger.LogWarning("TryInjectText: a modifier or the hotkey is still held down - not pasting");
                    return false;
                }
                if (_disposed) return false;
                if (TryInjectText(text, targetWindow, hotkeyVirtualKey)) return true;
            }
            return false;
        }

        internal static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs)
        {
            long end = Environment.TickCount64 + timeoutMs;
            while (!condition())
            {
                if (Environment.TickCount64 >= end) return false;
                await Task.Delay(15);
            }
            return true;
        }

        private static bool AnyKeyHeld(int hotkeyVirtualKey)
            => AnyKeyHeld(hotkeyVirtualKey, key => (GetAsyncKeyState(key) & 0x8000) != 0);

        internal static bool AnyKeyHeld(int hotkeyVirtualKey, Func<int, bool> isDown)
            => isDown(VK_SHIFT) || isDown(VK_CONTROL) || isDown(VK_MENU) || isDown(VK_LWIN) || isDown(VK_RWIN)
                || (hotkeyVirtualKey != 0 && isDown(hotkeyVirtualKey));

        // GetAsyncKeyState also reports the keys we send. HotkeyManager polls it, so without this a
        // Ctrl hotkey would see our Ctrl+V as a press. The tail covers a poll that just read the state.
        private static long sendingKeysUntilTick;
        internal static bool IsSendingKeys => Environment.TickCount64 < Interlocked.Read(ref sendingKeysUntilTick);
        internal static void MarkSendingKeys(bool sending)
            => Interlocked.Exchange(ref sendingKeysUntilTick, sending ? long.MaxValue : Environment.TickCount64 + 50);

        /// <summary>
        /// Pastes a finished dictation, but never into a window the user moved to after ending it
        /// (see <see cref="ChoosePasteWindow"/>). Returns false when nothing was typed; the caller must
        /// then keep the text on the clipboard and say so. Throws like InjectText.
        /// </summary>
        internal bool TryInjectText(string text, IntPtr targetWindow, int hotkeyVirtualKey = 0)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;

            IntPtr foreground = GetForegroundWindow();
            IntPtr pasteInto = ChoosePasteWindow(targetWindow, IsWindow(targetWindow), foreground,
                IsOwnWindow(foreground), CannotTakeText(ClassOf(foreground)));
            ErrorLogger.LogWarning($"TryInjectText: {text.Length} chars, target={targetWindow}, foreground={foreground}, pasting into={pasteInto}");
            if (pasteInto == IntPtr.Zero) return false;

            try
            {
                if (!PasteViaClipboard(text, pasteInto, onlyIntoTarget: true, hotkeyVirtualKey)) return false;
            }
            catch (Exception ex)
            {
                ErrorLogger.LogError("TextInjector.TryInjectText", ex);
                throw new InvalidOperationException($"Failed to inject text: {ex.Message}", ex);
            }
            ScheduleClipboardClear(text);
            return true;
        }

        /// <summary>The window to paste into, or Zero for none.</summary>
        internal static IntPtr ChoosePasteWindow(
            IntPtr target, bool targetExists, IntPtr foreground, bool foregroundIsOurs, bool foregroundCannotTakeText)
        {
            // No window to protect: whatever the user has in front, unless the text would vanish there.
            if (target == IntPtr.Zero)
                return foregroundIsOurs || foregroundCannotTakeText ? IntPtr.Zero : foreground;

            // Focus is only taken back from VoiceLite itself (the user looked at its window to check
            // progress). Taking it from another app would send what they type there into the target.
            return targetExists && (foreground == target || foregroundIsOurs) ? target : IntPtr.Zero;
        }

        // Taskbar, desktop, tray overflow, Alt-Tab / Task View (Windows 10 and 11).
        internal static bool CannotTakeText(string windowClass) => windowClass is
            "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or
            "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or
            "MultitaskingViewFrame" or "XamlExplorerHostIslandWindow" or "ForegroundStaging" or "TaskSwitcherWnd";

        // Start and Search are bare CoreWindows (store apps sit in an ApplicationFrameWindow). Search
        // takes text, so they may be pasted into, but nobody means them once they are closed.
        internal static bool IsShellClass(string windowClass)
            => CannotTakeText(windowClass) || windowClass == "Windows.UI.Core.CoreWindow";

        private static string ClassOf(IntPtr hWnd)
        {
            var name = new System.Text.StringBuilder(256);
            return GetClassName(hWnd, name, name.Capacity) > 0 ? name.ToString() : string.Empty;
        }

        private static bool IsOwnWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hWnd, out uint processId);
            return processId == (uint)Environment.ProcessId;
        }

        private void InjectViaClipboard(string text, IntPtr targetHandle)
        {
            PasteViaClipboard(text, targetHandle);

            // Auto-clear clipboard after a delay so transcribed content doesn't linger
            // on shared machines (esp. clinical workstations). Match-before-clear preserves
            // the user's clipboard if they copy something else in the interim.
            ScheduleClipboardClear(text);
        }

        private void ScheduleClipboardClear(string textToClear)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(CLIPBOARD_AUTO_CLEAR_DELAY_MS);
                    if (_disposed) return;

                    var thread = new Thread(() =>
                    {
                        try
                        {
                            string? current = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                            if (ShouldClearClipboard(current, textToClear))
                            {
                                Clipboard.Clear();
                            }
                        }
                        catch (Exception ex)
                        {
                            ErrorLogger.LogWarning($"Clipboard auto-clear failed: {ex.Message}");
                        }
                    });
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    thread.Join(TimeSpan.FromSeconds(2));
                }
                catch (Exception ex)
                {
                    ErrorLogger.LogWarning($"Scheduled clipboard auto-clear failed: {ex.Message}");
                }
            });
        }

        // Match-before-clear: only clear the clipboard if the transcription is still on it.
        // If the user copied something else in the 2s window, their content is preserved.
        // This is the privacy guarantee documented in PILOT.md.
        internal static bool ShouldClearClipboard(string? currentClipboard, string expectedText)
        {
            return currentClipboard != null && currentClipboard == expectedText;
        }

        /// <returns>false when <paramref name="onlyIntoTarget"/> is set and the target was not in front or a key was held, so no key was sent.</returns>
        private bool PasteViaClipboard(string text, IntPtr targetHandle, bool onlyIntoTarget = false, int hotkeyVirtualKey = 0)
        {
            bool pasted = false;
            // Acquire semaphore to serialize clipboard operations and prevent thread accumulation
            // if a previous operation timed out but is still running.
            if (!_clipboardSemaphore.Wait(TimeSpan.FromSeconds(5)))
            {
                ErrorLogger.LogWarning("Clipboard semaphore acquisition timed out - previous operation may be stuck");
                throw new InvalidOperationException("Clipboard operation busy. Please try again.");
            }

            Exception? workerException = null;
            // Use threadStarted instead of operationCompleted to avoid race conditions —
            // threadStarted is only written by the main thread, so no synchronization needed.
            bool threadStarted = false;

            try
            {
                // Clipboard requires an STA thread. The handle is captured by closure so
                // the worker uses the handle from the call site, not a shared instance field.
                Thread thread = new Thread(() =>
                {
                    try
                    {
                        SetClipboardText(text);
                        Thread.Sleep(CLIPBOARD_READY_DELAY_MS);
                        pasted = SimulateCtrlV(targetHandle, onlyIntoTarget, hotkeyVirtualKey);
                    }
                    catch (Exception ex)
                    {
                        workerException = ex;
                    }
                    finally
                    {
                        // Release semaphore when thread completes (even on timeout path)
                        // so the next operation can proceed.
                        if (!_disposed)
                        {
                            try { _clipboardSemaphore.Release(); }
                            catch (SemaphoreFullException ex) { ErrorLogger.LogError("TextInjector: SemaphoreFullException - double release detected (sync bug)", ex); }
                            catch (ObjectDisposedException) { }
                        }
                    }
                });

                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                threadStarted = true;

                if (!thread.Join(TimeSpan.FromSeconds(5)))
                {
                    ErrorLogger.LogWarning("Clipboard operation thread timed out - thread will release semaphore when done");
                    throw new InvalidOperationException("Clipboard operation timed out.");
                }

                if (workerException != null)
                {
                    throw new InvalidOperationException("Clipboard operation failed.", workerException);
                }

                return pasted;
            }
            catch (InvalidOperationException)
            {
                // Re-throw timeout/failure exceptions - semaphore released by thread
                throw;
            }
            catch (Exception ex)
            {
                // Only release semaphore if the thread never started.
                // Once thread.Start() succeeds, its finally block handles release.
                if (!threadStarted && !_disposed)
                {
                    try { _clipboardSemaphore.Release(); }
                    catch (SemaphoreFullException semEx) { ErrorLogger.LogError("TextInjector: SemaphoreFullException in catch - double release detected (sync bug)", semEx); }
                    catch (ObjectDisposedException) { }
                }
                throw new InvalidOperationException("Clipboard operation failed unexpectedly.", ex);
            }
        }

        // Static so the static CopyToClipboardWithDelay flow can share the same retry logic.
        private static void SetClipboardText(string text)
        {
            const int maxAttempts = 5;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    Clipboard.SetText(text, TextDataFormat.UnicodeText);
#if DEBUG
                    ErrorLogger.LogMessage("Text copied to clipboard successfully");
#endif
                    return;
                }
                catch (ExternalException)
                {
                    // 5ms, 10ms, 15ms, 20ms backoff between attempts.
                    if (attempt < maxAttempts - 1)
                    {
                        Thread.Sleep(5 * (attempt + 1));
                    }
                }
            }

            throw new InvalidOperationException("Unable to access clipboard.");
        }

        private bool SimulateCtrlV(IntPtr targetHandle, bool onlyIntoTarget, int hotkeyVirtualKey)
        {
            try
            {
#if DEBUG
                ErrorLogger.LogMessage($"Simulating Ctrl+V to window handle: {targetHandle}");
#endif

                // For long transcriptions the user may have clicked the VoiceLite window to check progress.
                // Restoring focus ensures Ctrl+V goes to the original target app.
                if (targetHandle != IntPtr.Zero && IsWindow(targetHandle))
                {
                    if (!SetForegroundWindow(targetHandle))
                    {
                        ErrorLogger.LogWarning($"SetForegroundWindow failed for handle {targetHandle} in SimulateCtrlV");
                    }
                    Thread.Sleep(50); // Allow window activation to complete
                }
                else if (targetHandle != IntPtr.Zero)
                {
                    ErrorLogger.LogWarning($"Target window {targetHandle} no longer valid in SimulateCtrlV, using current foreground window");
                }

                // Last look before the keystroke: the user may have switched or pressed a key since.
                if (onlyIntoTarget && (GetForegroundWindow() != targetHandle || AnyKeyHeld(hotkeyVirtualKey)))
                {
                    ErrorLogger.LogWarning($"Target window {targetHandle} is not in front, or a key is held, in SimulateCtrlV - not pasting");
                    return false;
                }

                MarkSendingKeys(true);
                keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYDOWN, 0);
                Thread.Sleep(KEY_MODIFIER_DELAY_MS);
                keybd_event(VK_V, 0, KEYEVENTF_KEYDOWN, 0);
                Thread.Sleep(KEY_RELEASE_DELAY_MS);
                keybd_event(VK_V, 0, KEYEVENTF_KEYUP, 0);
                Thread.Sleep(KEY_MODIFIER_DELAY_MS);
                keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, 0);

#if DEBUG
                ErrorLogger.LogMessage("Ctrl+V simulation completed");
#endif
                return true;
            }
            catch (Exception ex)
            {
                ErrorLogger.LogError("SimulateCtrlV failed", ex);
                throw;
            }
            finally
            {
                MarkSendingKeys(false);
            }
        }

        public bool CanInject()
        {
            try
            {
                return GetForegroundWindow() != IntPtr.Zero;
            }
            catch (Exception ex)
            {
                ErrorLogger.LogDebug($"CanInject check failed: {ex.Message}");
                return false;
            }
        }

        public string GetFocusedApplicationName()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero)
                    return "Unknown";

                GetWindowThreadProcessId(hwnd, out uint processId);

                try
                {
                    var process = Process.GetProcessById((int)processId);
                    return process?.ProcessName ?? "Unknown";
                }
                catch (ArgumentException)
                {
                    // Process exited between GetWindowThreadProcessId and GetProcessById.
                    ErrorLogger.LogDebug($"Process {processId} exited before name could be retrieved");
                    return "Unknown";
                }
            }
            catch (Exception ex)
            {
                ErrorLogger.LogDebug($"GetFocusedApplicationName failed: {ex.Message}");
                return "Unknown";
            }
        }

        // Copy text to the Windows clipboard and schedule it to auto-clear after 2 seconds.
        // Used by the auto-paste flow + the transcription history copy actions in MainWindow —
        // clinical workstations shouldn't have transcribed text lingering on a shared clipboard.
        // Match-before-clear preserves anything the user copies in the interim.
        public static void CopyToClipboardWithAutoClear(string text)
            => CopyToClipboardWithDelay(text, CLIPBOARD_AUTO_CLEAR_DELAY_MS);

        // Manual-paste flow: clinician dictates, then clicks into a target field and pastes
        // themselves. 30s hold balances "long enough to click in" against "shared workstation
        // privacy hygiene." Same match-before-clear guarantee.
        public static void CopyToClipboardForManualPaste(string text)
            => CopyToClipboardWithDelay(text, CLIPBOARD_MANUAL_PASTE_HOLD_MS);

        private static void CopyToClipboardWithDelay(string text, int holdMs)
        {
            if (string.IsNullOrEmpty(text)) return;

            // Retry with backoff (shared with the auto-paste flow), and THROW on failure —
            // the manual-paste flow must surface "Copy failed" to the user, not silently
            // leave the clipboard unchanged. Callers catch and notify.
            try
            {
                SetClipboardText(text);
            }
            catch (Exception ex)
            {
                ErrorLogger.LogWarning($"Clipboard SetText failed after retries: {ex.Message}");
                throw;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(holdMs);

                    var thread = new Thread(() =>
                    {
                        try
                        {
                            if (Clipboard.ContainsText() && Clipboard.GetText() == text)
                            {
                                Clipboard.Clear();
                            }
                        }
                        catch (Exception ex)
                        {
                            ErrorLogger.LogWarning($"Clipboard auto-clear failed: {ex.Message}");
                        }
                    });
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    thread.Join(TimeSpan.FromSeconds(2));
                }
                catch (Exception ex)
                {
                    ErrorLogger.LogWarning($"Scheduled clipboard auto-clear failed: {ex.Message}");
                }
            });
        }

        // Virtual key codes
        private const byte VK_CONTROL = 0x11;
        private const byte VK_V = 0x56;
        private const int VK_SHIFT = 0x10;
        private const int VK_MENU = 0x12; // Alt
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        // Key event flags
        private const uint KEYEVENTF_KEYDOWN = 0x0000;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, int dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        // Validate window handles before use — the window may have been closed between capture and injection.
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(IntPtr hWnd);

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;

            if (disposing)
            {
                try
                {
                    _clipboardSemaphore?.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed, ignore
                }
            }
        }

        ~TextInjector()
        {
            Dispose(false);
        }
    }
}
