# Changelog

All notable changes to VoiceLite are documented here.

Format based on [Keep a Changelog](https://keepachangelog.com/).

## [Unreleased]

## [2.5.7] - 2026-12-25

### Fixed
- **Quiet recordings no longer come back empty.** With a soft voice and a little background hiss, VoiceLite could return nothing for a whole recording. It now tries again when it heard someone speak but got no words.
- If you record and say nothing, sounds in the room are not tried again unless VoiceLite heard a voice, because that could type words nobody said.
- Long recordings are now worked through in short pieces, as translation already was, so your text appears sooner and sentences are less likely to go missing.
- Fixed distortion in the recorded sound when a loud word follows a pause.
- **Sentences that start with words like "3rd", "10am", "iPhone" or "mRNA" keep their spelling.** They came out as "3Rd", "10Am", "IPhone" and "MRNA".
- **Text Shortcuts that start or end with a symbol, such as "C++" or "what's up?", now work.**
- Custom Dictionary entries no longer change part of a longer word in languages with accents or other alphabets, such as "a" inside "año".
- Text Shortcuts and Custom Dictionary entries with an "i" in them now also match a capital "I" on Turkish PCs.
- A very large Custom Dictionary no longer closes VoiceLite, and an empty entry in the settings file no longer stops dictation.
- **The Tab key no longer becomes your hotkey by accident.** Moving through Settings with Tab stopped at the hotkey box and changed your hotkey. Tab and Shift+Tab now move on.
- **Adding a text shortcut:** the bottom of letters such as y and g is no longer cut off, the window says why Save is off, and Esc closes it.
- "Too short" now tells you to press, talk and press again when that is how your hotkey works. It used to tell everyone to hold the key.
- Settings and the shortcut window now fit on small screens with large scaling, so Save stays in view.
- "Model not installed" and the hotkey hint in Settings are no longer cut off. Gray, orange and green text is darker and easier to read.
- Messages about the microphone, the translation download and a hotkey used by another app are in plainer words. Screen readers now name the boxes and lists in Settings and in the shortcut window.

### Security
- VoiceLite checks a downloaded update again right before it starts it, and blocks changes to the file until the installer is running.

## [2.5.6] - 2026-12-25

### Fixed
- **The first window is no longer blank.** It now says what to press, with your own hotkey and recording mode.
- **No microphone at startup:** VoiceLite now keeps saying "No microphone found" until you plug one in, instead of "Ready". You do not need to restart it.
- **License messages say what to do** when a key does not work, is already on 3 PCs, or cannot be checked right now.
- Turning on Pro no longer asks for a restart, because none is needed. The Activate button no longer stays on "Checking…".
- **If your microphone disconnects while you are talking, you keep what you said.** VoiceLite types what it captured and tells you the microphone stopped.
- **Polish, Czech, Croatian, Slovenian, Swedish, Danish and Italian text no longer gets a capital "I" in the middle of a sentence.**
- **VoiceLite no longer adds its own commas before "and", "but" and "or".** Custom Dictionary entries and Text Shortcuts such as "terms and conditions" now work in long sentences too.
- Everyday words such as apple, windows and react are no longer capitalized as brand names.
- The hotkey no longer repeats while you hold it, and keeps working when Windows corrects its clock.
- **A damaged or briefly locked settings file no longer turns off Pro or wipes your data for good.** A locked file is left untouched. If the file is damaged, VoiceLite starts with default settings and keeps a copy of the old file as settings.json.bad for 30 days.
- **A half-unpacked speech model is no longer kept for good.** If VoiceLite was closed or the PC lost power while unpacking, it now notices and offers the download again. This also covers the translation model.
- A power cut while saving no longer leaves a half-written settings or license file, and an open "Failed to save settings" message no longer blocks later saves.
- A text shortcut may now contain its own trigger, such as "John" to "John Smith".
- You can reach the update link in the main window with the keyboard, and screen readers now name the license key box.

### Changed
- The first download window uses plainer words.
- Settings has two new links: "Lost your key? Get it sent again" under Account, and "Get help" under About & updates.

## [2.5.5] - 2026-12-25

### Fixed
- **Holding the hotkey for a very long time no longer loses the recording.** Hold to talk now stops by itself after 5 minutes and transcribes what you said, as toggle mode already did.
- **Your text no longer lands in the wrong window.** If you switch to another window while VoiceLite is working, it does not type there. The text stays on the clipboard for 30 seconds and a notification tells you to press Ctrl+V. The same happens if you are still holding down keys such as Ctrl or Alt.
- **A failed dictation now says why.** The status line shows a short plain message instead of "Error" or "Ready", and it stays until your next dictation.
- A slow first start no longer makes VoiceLite give up on your first dictation.
- With Ctrl alone as the hotkey, VoiceLite no longer mistakes its own paste for you pressing the hotkey.
- If another program briefly blocks the license file when VoiceLite starts, Pro stays active.
- Translate to English (Pro) is faster on long recordings with little or no speech.
- The hotkey is shown correctly, as "Ctrl + Alt + Space" and not "Ctrl + AltSpace".
- The setup screen shows its whole Download button and explains the download in plain words.

### Changed
- If you used to click into the target window while VoiceLite was still working, press Ctrl+V there instead. If VoiceLite itself or the taskbar was in front when you stopped talking, it still types into the window you open next.
- The bundled speech library no longer contains a text-to-speech part that VoiceLite never used.

## [2.5.4] - 2026-12-23

### Fixed
- **Translate to English (Pro) no longer comes back empty so often.** Clear speech, Spanish above all, could give no text at all. VoiceLite now tries again in a slightly different way when that happens.
- **Translate to English (Pro) now handles long dictations.** Before, sentences could go missing after about 20 to 30 seconds of talking, and very long ones failed. VoiceLite now translates your speech in short pieces, split where you pause, and joins the text.

### Security
- Updated a bundled component (System.Text.Json) that had two known security issues.

Normal dictation works as before.

## [2.5.3] - 2026-12-22

### Fixed
- **New installs can download the speech model again.** The model file was replaced at its source, so VoiceLite refused the new file and setup could not finish. VoiceLite now expects the current file and unpacks it correctly.
- If the model download still fails, the message now says in plain words what to try.

### Changed
- The speech model now downloads from VoiceLite's own GitHub page first. If that does not work, VoiceLite tries the original source automatically. Both downloads are checked before they are used.
- The first-launch text now shows the real download size, about 488 MB.

If VoiceLite already works on your PC, your speech model stays as it is and is not downloaded again.

## [2.5.2] - 2026-09-22

### Fixed
- **A fresh install no longer closes itself after the first-launch model download** — it now goes straight to the main window.
- **A failed in-app update no longer disappears silently** — the installer is waited for, a stalled download is cancelled instead of hanging forever, and the outcome is shown in the app and in a tray notification. The installer writes its log to `%LOCALAPPDATA%\VoiceLite\logs\update-setup.log`.
- The update banner and the installer handshake are tolerant of Windows asking for permission mid-update, and a VoiceLite belonging to another logged-in user is no longer mistaken for a stale copy of yours.
- Two microphones with the same name (for example twin USB headsets) no longer collide: the saved slot breaks the tie.
- Settings: a microphone is only saved when you actually chose one, the old "Default Microphone" placeholder is cleared, Esc restores the previous hotkey, a hotkey that failed to register can be retried, and the level meter starts once.
- Status messages: a stop that produced no audio is reported as a failed recording instead of silence, the "Ready" reset no longer fires twice, and the toggle-mode auto-stop text shows the real limit.
- The hot-mic auto-stop still shows a tray notification when the recorder has already died.
- Error messages and help text no longer point at Settings tabs and buttons that were removed in 2.5.0.
- Several failure paths inside model install, microphone monitoring and text injection now log in Release builds instead of only in Debug builds, so support logs show what went wrong.

### Added
- **Recording indicator** — a small pill at the bottom-centre of the screen while you dictate. It never takes focus; turn it off in Settings.

### Changed
- CI: the web tests run on Node 22 (the previous Node 20 runner could not find the test files, which is why the "PR Tests" check showed as failed on every release since 2.4.1).
- Website: Next.js 16.2.10 → 16.3.8, nanoid 5.1.16 and a deepmerge-ts override clear the security advisories that failed the CI `npm audit` gate (one Next.js advisory was rated critical).
- The installer script is compile-checked on every pull request instead of only when a release is cut.

## [2.5.1] - 2026-09-19

### Fixed
- **The in-app updater opens again** — in 2.5.0, clicking the "Update available" banner did nothing because the update window failed to load. If you are on 2.5.0, download this version from the website once; later updates install from inside the app.

## [2.5.0] - 2026-09-19

### Fixed
- **The saved microphone is found by name every time you dictate** — after a re-plug Windows can renumber devices, and VoiceLite could silently record from the wrong (silent) one.
- An empty transcription now names the microphone it used, in red when that mic was silent, so a dead input is obvious.
- The 5-minute toggle-mode auto-stop shows a tray notification instead of a pop-up that could block the app mid-recording.
- An older VoiceLite still running in the background and holding the hotkey is detected at launch, with an offer to close it.
- Launching VoiceLite a second time brings the existing window forward instead of showing a "check the system tray" message.

### Added
- **In-app updates** — "Download and install" fetches the new installer, verifies its SHA-256 hash, installs silently, and relaunches. You can also skip a version. A persistent "Update available" banner replaces the easy-to-miss launch notification, and VoiceLite re-checks daily.
- **Rebuilt Settings window** — left-hand navigation, a live microphone level meter (with a "No signal" warning), and a check that refuses a hotkey another program already owns.

### Changed
- The installer closes a running VoiceLite before updating.
- Recording and transcription state moved into a single tested state machine (internal; no behavior change intended).

## [2.4.1] - 2026-07-21

### Fixed
- **Pro license no longer resets to Free on a cold start** — settings loaded before the stored license was read, so a fresh launch wiped the Pro tier and could permanently destroy a legacy license key.
- Payment webhook: failed license fulfillment is retried instead of silently dropped, and a partial refund no longer revokes the license (only a full refund does).
- A dictation that timed out can no longer paste its text minutes later into whatever window happens to be focused.
- Fixed a shutdown crash when the app closed mid-transcription.
- Settings Cancel actually cancels — the dialog edits a draft and applies changes only on Save/Apply.
- Speech model downloads are verified and installed atomically, so an interrupted download can't corrupt the active model.
- Device fingerprint fallback is persisted when WMI fails, so repeat launches no longer burn the 3-device activation limit.

## [2.4.0] - 2026-07-20

### Added
- **Translate to English (Pro)** — optional offline speech translation. Speak Spanish, French, or German and VoiceLite inserts the English translation. Powered by NVIDIA Canary 180M Flash (CC-BY-4.0) via Sherpa-ONNX; the ~154MB model installs on demand from Settings and audio never leaves the PC. Off by default — existing transcription behavior is unchanged.

## [2.3.0] - 2026-07-18

### Fixed
- Cancelled recordings no longer paste text — cancelling now discards the audio instead of transcribing and injecting it.
- "Minimize to system tray" works again.
- Second app launch no longer starts a duplicate instance (single-instance guard; the existing window is brought forward).
- Post-processing no longer lowercases proper names.
- Pinned history items are now actually preserved — exempt from both the 250-item cap and the 7-day startup purge.
- Recordings too short to transcribe now show feedback instead of failing silently.
- First-launch model install hardened: download is cancellable, checks free disk space up front, survives slow connections (stall detection instead of a flat timeout), and installs atomically — an interrupted or truncated download can no longer leave the app unable to start.
- No more seconds-long freeze after changing settings — the speech engine reloads in the background.
- More accurate speech detection: fixed a WAV-header parsing bug that fed the voice-activity detector misaligned audio.
- Uninstalling while VoiceLite is running now aborts cleanly instead of half-removing files.

### Changed
- Custom Dictionary is now correctly Pro-only (it was previously applied for all users despite being a Pro feature).
- Faster audio capture processing (noise gate and gain control are now constant-time per sample).

### Web (deployed separately)
- Device deactivation endpoint — a license seat can now be freed without contacting support.
- License email delivery hardened (fewer silently lost license emails after purchase).
- Site download version and copy corrected to match the actual release.

## [2.2.0] - 2026-07-17

### Fixed
- **Transcription preset (Speed/Balanced/Accuracy) now takes effect immediately** — previously changing it did nothing until app restart (the recognizer is now rebuilt on the next transcription after a change).
- **Failures are no longer silent**: if a recording can't be saved to disk, or transcribed text can't be pasted into the target app, the status bar now shows a red error (text remains available in History).

### Changed
- Internal Whisper-era class/property names renamed to match the real Parakeet engine (`TranscriptionService` et al.). No user-facing impact; `settings.json` stays fully compatible.
- Codebase cleanup: removed the abandoned Tauri experiment, obsolete tests, and stale pre-v2.0 documentation. Core transcription now has functional test coverage.

### Web (deployed separately)
- Stripe webhook retries now correctly re-process after transient failures (previously a payment could complete without a license being issued until manual reconciliation).
- Device-activation accounting now also applies to legacy clients that don't send a machine ID; checkout endpoint is rate-limited.

## [2.1.2] - 2026-05-26

### Fixed
- AutoPaste-off flow now holds transcription on the clipboard for 30s (match-before-clear) so it can actually be pasted manually.

### Added
- Installer `[UninstallDelete]` support: uninstall preserves user data by default; pass `/PURGEDATA` to wipe `%LOCALAPPDATA%\VoiceLite`.

## [2.1.1] - 2026-05-25 *(committed, never tagged/released — superseded by 2.1.2 the next day)*

### Added
- Startup update check (GitHub releases) with tray notification.
- Uninstall preserves user data by default.

## [2.1.0] - 2026-05-25

### Added
- **Custom Dictionary** — user-defined text replacements applied post-transcription; first concrete Pro feature (UI tab is Pro-gated).

## [2.0.2] - 2026-05-25

### Changed
- Settings UI honesty pass — removed/relabeled controls that no longer applied post-migration.

## [2.0.1] - 2026-05-25

### Fixed
- Code-review fixes from the v2.0.0 migration; removed tracked GGML leftovers.

## [2.0.0] - 2026-05-24 — **Parakeet migration**

### Changed
- **Speech engine replaced entirely**: Whisper.net + 5 GGML models → Sherpa-ONNX running NVIDIA Parakeet TDT 0.6B v3 (single model, in-process, CPU-only, 25 European languages). Faster than Whisper Large v3 with better WER and no hallucination-on-silence.
- Model is downloaded on first launch (~640MB) instead of bundled.

### Removed
- Whisper.net, GGML model lineup (tiny/base/small/medium/large), model-tier Pro gating.

## [1.4.0.0] - 2026-02-15

### Added
- **Whisper.net in-process**: Migrated from whisper.cpp subprocess to Whisper.net 1.9.0 (C# P/Invoke). Model loads once into memory; subsequent transcriptions reuse it (2-10x faster). No more subprocess management, zombie processes, or temp WAV files.
- **Silero VAD preprocessing**: Runs Silero VAD v5 (ONNX) as a preprocessing step before Whisper. Detects speech segments and trims silence to reduce hallucinations from long pauses. Pipeline: HPF → NoiseGate → AGC → VAD → Whisper. Controlled by existing EnableVAD setting (default on, threshold 0.35).
- **large-v3-turbo-q8_0 model**: New "Turbo" tier (874MB, Q8_0 quantized) — near Ultra accuracy at 3x the speed.

### Removed
- Old whisper.cpp subprocess binaries (~60MB): whisper.exe, whisper.dll, ggml.dll, libopenblas.dll, clblast.dll, SDL2.dll
- Dead download scripts: create-release.ps1, download-whisper.ps1/.py/.bat
- Dead installer files: Product.wxs, Add-VoiceLite-Exclusion.ps1
- Dead code: AsyncHelper.cs, unused Settings properties, ResolveVADModelPath()

### Changed
- FluentAssertions → AwesomeAssertions 9.3.0
- Test count: 375 → 412 passing, 35 skipped (15 new VAD tests)

### Dependencies
- Added: Microsoft.ML.OnnxRuntime 1.17.3, Whisper.net 1.9.0, Whisper.net.Runtime 1.9.0
- Added: System.Text.Json 10.0.0 (required by Whisper.net)
- Removed: Microsoft.Extensions.DependencyInjection

## [1.3.0.0] - 2026-02-14

### Changed
- **Architecture**: Removed dead DI infrastructure — interfaces, controllers, ViewModels, SettingsService, ServiceConfiguration (~4800 lines deleted)
- **Settings**: Removed 15 unused properties (SelectedModel, UseGpu, HotkeyKey, GlobalHotkey, etc.)
- **AsyncHelper**: Removed unused WrapEventHandler, RunOnUIThread, RunOnUIThreadAsync methods
- **TextInjector**: Removed no-op SetTypingDelay method (adaptive delays used instead)
- **TranscriptionHistoryItem**: Consolidated duplicate truncation logic into TextAnalyzer.Truncate()
- **LicenseService**: Fixed misleading "lifetime license" log message → "14-day cached result"

### Fixed
- **Web: Rate limiter**: Skip rate limiting when Upstash unavailable to prevent license activation failures
- **Web: Rate limiter**: Thread-safe in-memory fallback with AsyncLock
- **Web: Email**: Added retry logic with exponential backoff (3 attempts)
- **Web: Licensing**: Subscription status defaults to fail-closed for unknown Stripe statuses
- **Web: Rate limits**: Increased license validation rate limits to reduce TooManyRequests errors
- **Web: Resend-email**: Fixed Zod validation using .issues instead of .errors
- **Web: Prisma**: Removed duplicate index on LicenseActivation.licenseId
- **Web: Email retry**: Fixed off-by-one in exponential backoff delay calculation

### Updated
- FluentAssertions → AwesomeAssertions 9.3.0 (test assertion library)
- coverlet.collector → 6.0.4
- H.InputSimulator → 1.5.0
- GitHub Actions v3 → v4

## [1.2.0.14] - 2026-01-18

### Fixed
- **LicenseService**: All shared field reads now synchronized with `_cacheLock`
- **HardwareIdService**: Fixed double-release bug in AbandonedMutexException handler
- **TextInjector**: Fixed race condition where concurrent InjectText() calls could target wrong window

## [1.2.0.13] - 2026-01-18

### Fixed
- **LicenseService**: SaveLicenseKey() and RemoveLicenseKey() field updates moved inside lock
- **HardwareIdService**: Added named mutex for cross-process file synchronization
- **HardwareIdService**: Cached timeout fallback ID to prevent device limit exhaustion
- **TextInjector**: Removed shared `_targetWindowHandle` field — now captured locally per call
- **TextInjector**: Made `_disposed` volatile for cross-thread visibility

## [1.2.0.12] - 2026-01-18

### Security
- Thread safety audit of LicenseService, HardwareIdService, and TextInjector
- File I/O operations moved outside locks to prevent blocking

### Fixed
- Race conditions in license validation caching
- Potential torn reads on shared state fields

## [1.2.0.11] - 2026-01-18

### Fixed
- Installer filename now correctly matches version (was hardcoded to 1.2.0.8)

### Changed
- Inno Setup uses preprocessor variable for single version source

## [1.2.0.10] - 2026-01-18

### Security
- DPAPI encryption for machine_id.dat — prevents device limit bypass via file copy
- Settings tampering protection — detects manual edits to settings.json
- Reduced license cache from 30 days to 14 days — faster revocation detection
- Email format validation in webhook — prevents malformed data

### Fixed
- TextInjector reliability improvements and thread safety
- ProFeatureService thread-safe RefreshProStatus
- TranscriptionHistoryService O(n log n) cleanup instead of O(n²)
- Timer race condition fixes in MainWindow

## [1.2.0.9] - 2026-01-18

### Security
- License activation security hardening
- Rate limiting changed from fail-open to fail-closed
- Device activation race condition fix (transaction-based)
- Webhook idempotency using atomic INSERT

## [1.2.0.8] - 2025-01-17

### Added
- Startup toggle — launch VoiceLite with Windows
- Structured logging — better debug output format
- Test audio — verify microphone works from settings

## [1.2.0.7] - 2025-01-16

### Fixed
- Thread safety and resource management issues
- Critical race conditions in audio processing

## [1.2.0.6] - 2025-01-15

### Fixed
- Fallback to base model when selected model missing
- Production security and logging improvements
- Webhook idempotency bug
- Self-service license retrieval
- Fail-open rate limiting when Upstash disabled

### Added
- SEO improvements (robots.txt, sitemap, JSON-LD schemas)

## [1.2.0.5] - 2025-01-14

### Fixed
- Critical email and webhook issues
- LicenseActivation field names
- Missing Prisma models and relations

## [1.2.0.4] - 2025-01-12

### Fixed
- HotkeyManager.UnregisterCurrentHotkey build error

### Changed
- Refactored HotkeyDisplayHelper for consistent modifier formatting

### Removed
- Legacy publish artifact directory

## [1.0.96] - 2024-12-xx

### Added
- Q8_0 quantization for 67-73% faster inference
- Multiple AI models (Base, Small, Medium, Large)
- Pro tier with model downloads

### Fixed
- Model files gitignore issue

## [1.0.94] - 2024-12-xx

### Fixed
- Release logging disabled issue (silent failures)
- Process disposal timeout for zombie whisper processes
