# PLAN — Living Plan

This is the **living plan** for the repo. It is the single source of truth for what is
being worked on, kept current at all times and committed on the `develop` branch so any
machine can pull the latest state and continue. Always update this file together with the
code change it describes.

**Status markers:** `[ ]` todo · `[~]` in progress · `[x]` done · `[!]` blocked/failed

---

- **Last updated:** 2027-01-02
- **Branch:** perf/measure-read-buffer
- **Now working on:** PR #263 waits for review and merge

---

## Active

- [~] **7.0.1 review (34 issues).** 8 OpenSpec changes in `openspec/changes/` cover all of them
  (`always-end-and-report`, `safe-download-setup`, `safe-download-files`, `writer-queue-accounting`,
  `faster-read-loop`, `errors-and-retries`, `safer-links`, `release-and-housekeeping`). The 2 critical
  and 3 high issues are fixed with tests in a PR into `develop` (C1, C2, H1, H2, H3). Medium and low
  issues are still open in their changes.

## Done (this session)

- [x] **Speed limit test failed when AppVeyor stopped for a second** (PR #263). The test ended inside the stop, so the limiter had no time left to repay it. It now leaves out an unfinished last step. With deliberate 0.9 s stops it failed 0 of 180 times (old test: 48) and still failed 79 of 180 with the first limiter. See [the experiment](https://github.com/bezzad/Downloader/actions/runs/53199937269).

- [x] **Write queue test hung on AppVeyor** (PR #263). The test could wait for a fourth packet that never comes. On Windows its old loop hung 8 times in 26 million runs, with the original library too, and always with an empty queue. Taking exactly three packets hung 0 times in 28 million. See [the experiment](https://github.com/bezzad/Downloader/actions/runs/53196483939).

- [x] **PR #263: speed limit on a busy computer, and final measurements** (`c46bb4c`). Late wake-ups are repaid, so the limit holds under load. The eight-chunk slowdown was noise (30 pairs per case). 32 KiB stays the default. See [measurements](openspec/changes/faster-read-loop/design.md).

- [x] **Reproduce PR #263 regressions** (`e7afd2f`). [Windows](https://github.com/bezzad/Downloader/actions/runs/53027155871) reached 47% and 26% of 10 and 20 MiB/s with 32 KiB reads. Short reads, late EOF, pause and queue shutdown also failed.

- [x] **Read loop and buffer sizing** (PR #263, `bb3f556`, `6afc967`, `11b6b00`) — selected 32 KiB from 1,080 trials, fixed throttling, timeout reuse and write queue accounting. All 43 focused tests passed before adjusting the default from 16 to 32 KiB. See [measurements](openspec/changes/faster-read-loop/design.md).

- [x] **Release v7.1.1** (2026-12-26, `3cf0340`) — write-only file handle for NFS (#261, PR #262), `OpenRead()` reopens a disposed read stream, `Resume()` always clears the pause.

- [x] **`release.yml` uses nuget.org Trusted Publishing** (2026-12-26) — the old `NUGET_API_KEY` was refused (403) for v7.1.1, and new keys last at most 30 days. The next release is its first real run; then the `NUGET_API_KEY` secret can be deleted.

- [x] **Fix: `IsPaused` stayed true after `Resume()`** (2026-12-26) — found by AppVeyor (`PauseResumeDownloadTest`, net10.0,
  build 55343031). A download that finished between `Pause()` and `Resume()` made `Resume()` do nothing. Now `Resume()` always
  clears the pause and a finished download keeps its status. Test: `ResumeClearsThePauseOfADownloadThatFinishedMeanwhile`.
  `PauseResumeDownloadTest` also waits for its progress handler before it checks.

- [x] **#261: write-only file handle** (2026-12-26) — merged PR #262 (slow NFS downloads); `OpenRead()` reopens a disposed read stream (`b9504e5`).

- [x] **Release v7.1.0** (2026-11-14) — the 2 critical and 3 high fixes of the 7.0.1 review (PR #258, `d4ce9d9`): storage errors end the download (`StorageException`), the end is always reported, a setup error no longer hangs, resume checks the file, one writer per temp file.

- [x] **Release v7.0.2** (2026-11-14) — #259: `FlushAsync` waits only for the blocks given before it (flush marker in the write queue) and flushes the file to the disk. PR #260 (`3d00295`). Tests: `ConcurrentStreamFlushTest`.

- [x] **Fix: disk space check measured the wrong file system (v7.0.1).** Found in the Desktop Snap: `/` (20 GB) was checked instead of `/home` (145 GB). Now the mount that holds the target is used (links followed, longest prefix), a resume needs only the missing bytes, and the message names needed/free/mount. Tests: `DiskSpaceTest`, `DiskSpaceCheckTest`, `MountLayoutTest` (tmpfs in Ubuntu CI).

- [x] **Release v7.0.0** (2026-11-07) — #256: `DownloadProgressChanged` raised one call at a time, in order; memory buffer hang fix. Breaking: live streaming uses one chunk, `EnableLiveStreaming` fixed while running, `ConcurrentStream.Write/WriteAsync` internal.
- [x] **#256: `DownloadProgressChanged` one call at a time.** The storage writer reports written bytes; one deliverer raises the event (newest value, or every block in live mode). Live streaming = 1 chunk with a memory limit; `EnableLiveStreaming` throws if changed while running. Draft PR into `develop`. Review pass: fixed 3 rare races (last total could be lost, totals did not add up, wake-up could be missed); unit tests in `ProgressOutboxTest`.

- [x] **Release v6.0.1** (2026-11-03) — fixes a 6.0.0 regression: a `Pause()` while the download is starting is kept again.
- [x] **Fix: Pause() while starting was lost (6.0.0 regression).** Only finished downloads ignore Pause/Resume now; test `PauseWhileStartingIsKept`. Found by Downloader.Desktop CI.
- [x] **Release v6.0.0** (2026-11-02) — 5.11.0 was never published, so 6.0.0 ships its fixes too. Breaking: strict TLS check, system proxy when `Proxy` is null. Plus range-answer check, safer resume, caller config kept, retry loop, serial one-connection test.

- [x] **More tests (2026-11-01).** Line coverage 88.6% -> 91.7%, branch 78.1% -> 82.8% (net10.0).
  Found: a packet refused by a disposed `ConcurrentPacketBuffer` stays in the queue (see `safer-resume`).
- [x] **OpenSpec `sanitize-server-file-name`** — server file names are cleaned, `filename*=` is read.
- [x] **OpenSpec `no-auth-on-redirect`** — `Authorization` only goes to the original scheme/host/port.

- [x] **Full code and docs review (2026-10-29).** Docs that did not match the code were fixed
  (README defaults/links/AOT/docker command, `RequestConfiguration` XML docs copied from
  `HttpWebRequest`, `src/CLAUDE.md`). Code issues were NOT changed: 16 OpenSpec changes with
  step-by-step `tasks.md` were added under `openspec/changes/` (priority table in `src/CLAUDE.md`).

- [x] **Release v5.10.2** — #251 `TaskCompletionSource` continuations run asynchronously (`a0548cd`, `e773eea`).

- [x] **#251: `TaskCompletionSource` continuations ran inline.** `PauseTokenSource` and
  `AbstractDownloadService._taskCompletion` now use `RunContinuationsAsynchronously`, so `Resume()`
  does not run paused work on its caller's thread and a `CancelTaskAsync()` caller does not resume on
  the download thread. New tests fail on the old code.

- [x] **Release v5.10.1** — chunk i uses url i % count again in parallel downloads (`78283ba`); found by `DownloadAFileFromMultipleUrlsWithMultipleChunksTest` on CI after v5.10.0.

- [x] **Release v5.10.0** — #245 dynamic range scheduling, #247 and #248 fixes. Version bump, notes and CHANGELOG.

- [x] **#248/#247 review follow-ups.** A passing 5xx on the first `Range: 0-0` probe no longer
  turns off range support (the Range probe is asked once more after the no-Range retry answers);
  the probe is retried (at most 3 times) when the server answers with a transient status
  (503/429/504/408), while an unreachable host still fails fast; the #247 speed-limit test no longer depends on a stopwatch. New tests fail on the old code.

- [x] **#248: an error response to the header probe was taken for the file** (`b20d132`).
  `SendRequestAsync` now keeps response headers only for a success or a redirect, so the no-Range
  retry really re-probes and a file is never sized by an error body. Added `Issue248Test` and the
  dummy-server `fail-first/{failures}` endpoint.

- [x] **#247: thread safety of live `DownloadConfiguration` properties** (`32af61f`).
  `MaximumBytesPerSecond`, `ActiveChunks`, `BufferBlockSize` and `EnableLiveStreaming` (and the
  throttle's bandwidth limit) use `Interlocked`, and `PropertyChanged` fires once per change. No
  write-protection added (it would break callers that change the config). Added `Issue247Test`.

- [x] **Let idle parallel workers split the largest active unfinished tail** (`a72c53f`). Existing
  queued chunks remain first; an idle worker can then split the largest active unconsumed tail at
  a committed byte boundary. Added exact-coverage, repeated-steal, threshold, pause/resume,
  cancellation/resume, completion-order, and final-byte tests; the full net10.0 suite passed
  545/545 and all target frameworks build with zero warnings.

- [x] **Install the .NET 11 preview SDK in AppVeyor** (`4bc5647`). The solution already targets
  `net11.0`; AppVeyor now installs the latest public .NET 11 preview before restore. YAML parsing,
  channel resolution, and a full Release solution build (zero warnings/errors) passed locally.

- [x] **Released v5.9.8** (tag `v5.9.8`, fix commit `148ff23`, bump `bdb8fe0`) — cut with
  `scripts/release.sh` once the whole CI matrix (Ubuntu + macOS + Windows) was green on `c93b892`;
  the tag-triggered `release.yml` packed and published to nuget.org + GitHub Packages and attached
  the packages to the GitHub Release, which carries curated notes. Ships the stop/retry
  `NullReferenceException` fix below. `Downloader.Desktop` bumped from 5.9.7 onto it.

- [x] **CI stability after the NRE fix.** The first push went out on local green only and CI then
  showed a **net11.0** failure in `SerialDownloadIntegrationTest.TestStopDownloadWithCancellationToken`
  (`Assert.True(downloadProgress > 10)`). Cause: the test's own `peak = Math.Max(peak, value)` is a
  read-modify-write, and several chunks raise progress concurrently — two chunks read the same old
  value and the larger write is lost, so a run that cancelled above 10% could assert against a peak
  below it. Fixed with an atomic `RecordPeak` (CAS loop) at both sites in `DownloadIntegrationTest`.
  The new `RetryAfterStopStressTest` soak is now **opt-in** (`NRE_STRESS_ITERATIONS`): hundreds of
  real downloads across lanes both lengthened the Windows job and loaded the machine enough to make
  timing-sensitive tests flake. Deterministic cover stays in CI via `StopRaisesNoNullReferenceTest`.
  Also folded in CodeFactor's parenthesis fix (PR #244, closed). The "Claude Code Review" workflow
  failure on that bot branch was infrastructure — it refuses runs initiated by `codefactor-io`.

## Todo

_(queued tasks — marked `[ ]`)_

_(no queued tasks)_

## Done

- [x] **A stop must never leave a `NullReferenceException` behind.** A download that had in fact
  finished was reported to the consumer as "Failed — Object reference not set to an instance of an
  object." (Downloader.Desktop's `MemoryReleaseTests.A_released_stopped_row_can_be_retried_to_completion`,
  macOS CI run 35618287475). **Cause:** both dispatch loops start *every* chunk task eagerly
  (`GetChunksTasks(...).ToList()`) and then await them one at a time, so a stop abandons every chunk
  the loop had not reached yet. Those chunks are still inside their read loops and still raise
  progress events while `StartDownload` has already run the terminal path — which closes the package
  storage and sets `Package.Storage` to `null`. Every progress event runs
  `AbstractDownloadService.UpdatePackage`, which wrote the auto-resume metadata through
  `Package.Storage.Write(...)` with no guard, so the abandoned chunk threw an NRE; once the chunk's
  cancellation token is no longer the one in force that NRE becomes the download's `_chunkError` and
  reaches the consumer as `DownloadFileCompleted(e.Error = NullReferenceException)`. **Fixes** (all
  on the same "teardown races in-flight work" theme): `UpdatePackage` reads `Package.Storage` once
  and skips the best-effort metadata write when it is gone; `ActiveChunks` survives a
  `ParallelSemaphore` that `Clear()` already disposed; `OnDownloadFileCompleted` no longer
  dereferences a `_taskCompletion` a concurrent `Dispose()` nulled (which used to swallow the
  completion event entirely); `DownloadPackage.FlushAsync`/`CloseAsync` read `Storage` once instead
  of check-then-use. **Tests:** `IntegrationTests/IssuesTest/StopRaisesNoNullReferenceTest.cs`
  (deterministic — holds an abandoned chunk inside its progress event across the terminal state;
  raises 7 NREs on the old code, none on the fixed code) and
  `IntegrationTests/IssuesTest/RetryAfterStopStressTest.cs` (bounded stop→dispose→retry stress over
  cancel point × chunk count × parallel × server variant × throttled/instant). Note: the pure
  timing-driven race did **not** reproduce on Linux in ~3,000 stop/retry sequences — the window is
  one read-iteration wide, which is why it only shows on slow macOS CI.

- [x] **Released v5.9.7** (tag `v5.9.7`, feature commit `216c21a`) — packed and published to
  nuget.org + GitHub Packages by the tag-triggered `release.yml`; GitHub Release carries curated
  notes. Adds `RemoteFileInfo.ContentType`: the server's `Content-Type` header (or `null` when
  none was sent), exposed alongside file name/size/range-support from the same no-extra-request
  probe. Requested by `Downloader.Desktop`'s `categorize-downloads-by-type` change, which
  MIME-classifies a file whose name carries no usable extension.

- [x] **Released v5.9.6** (tag `v5.9.6`, fix commit `632ccdc`) — packed and published to
  nuget.org + GitHub Packages by the tag-triggered `release.yml`; GitHub Release carries curated
  notes. Ships the silent-completion fix: a download always reports a terminal state now, a pause
  landing after the last byte is reported Completed instead of discarded, and any other unexpected
  state fails with an `IncompleteDownloadException` naming it.

- [x] **A download must always report a terminal state.** `StartDownload`'s final `else` (an
  "unexpected" terminal state) only logged a warning and returned, so no `DownloadFileCompleted`
  was ever raised: an event-driven consumer's download sat "in progress" for ever with no error,
  no file and nothing to retry. Reached through the public API by pausing exactly as the chunks
  finish. Two changes: that state now sends a `Failed` completion carrying an
  `IncompleteDownloadException` that names the state and the byte counts, and a pause that lands
  after every byte arrived is reported as **Completed** instead of being discarded
  (`IsEveryByteReceived`). Found from Downloader.Desktop issue #9, where a row stayed Running
  against a server that refused its requests. Tests:
  `IntegrationTests/IssuesTest/CompletionSignalTest.cs` (the pause case fails against the old
  code); full suite 533/533 green on net10.0.

- [x] **Released v5.9.5** (tag `v5.9.5`, bump commit `6414ca8`) — published 2026-07-20 to
  nuget.org + GitHub Packages via the tag-triggered `release.yml`; GitHub Release
  https://github.com/bezzad/Downloader/releases/tag/v5.9.5 with curated notes (added
  post-publish; the release body and csproj `PackageReleaseNotes` were empty at tag time).
  Ships: issue #239 file-delete retry + clear external-lock error, the
  `RemoteFileResolver` connect-timeout fallback fix, and the .NET 11 preview target.
  CHANGELOG 5.9.5 section filled in the same doc commit.

- [x] **.NET 11 support.** Added `net11.0` (SDK 11.0.100-preview.5) to all four projects:
  library (`net8.0;net9.0;net10.0;net11.0`), DummyHttpServer (`net8.0;net10.0;net11.0`),
  Test + Sample (`net10.0;net11.0`). CI workflows (ubuntu/macos/windows/release) install the
  11 preview SDK via a separate `actions/setup-dotnet` step with `dotnet-quality: preview`
  (separate step so GA 8/9/10 don't get preview quality). All three OS CI legs green;
  shipped in v5.9.5. (cac0977)
  - [x] **CI fix**: Windows leg crashed with a fatal access violation (0xC0000005 in
    `Mono.Cecil.Pdb.NativePdbWriter`) while Fody wove the `net11.0` test assembly. The test
    project forced `DebugType=full` (native Windows PDBs); switched it to `portable` so Fody's
    Mono.Cecil writes managed cross-platform PDBs and avoids the crashing native COM writer. (6500987)
    macOS leg failure was an unrelated flaky 503 in `Issue231Test` (transient dummy-server transport
    error), not a regression.

- [x] **Fix stale/flaky `RemoteFileResolverTest.GetFileInfoOnUnreachableHostFallsBackToUrlNameTest`**
  — found while re-verifying the issue #239 fix. `RemoteFileResolver.GetFileInfoAsync` had
  `catch (OperationCanceledException) { throw; }` unconditionally before its best-effort fallback
  catch. `TaskCanceledException` (a subtype of `OperationCanceledException`) is also what
  `HttpClient`/`SocketsHttpHandler` throws internally on a `ConnectTimeout` — even though the
  caller's own `cancelToken` was never signaled — so a slow/black-holed unreachable host
  propagated that timeout as an exception instead of falling back to the URL-derived file name,
  breaking the method's documented "resilient: on a network/server error it falls back"
  contract. Fixed by gating the rethrow on `cancelToken.IsCancellationRequested` (same
  cancellation-flag-not-just-type rule as issue #225). Full suite 529/529 passing after the fix.

- [x] **Fix issue #239** (rare `IOException: file in use` on the `.download` temp file) —
  `DownloadService.ProvideDownloadOnFile`, `DownloadPackage.TrySetCompleteState`, and
  `FileHelper.CheckFileExistPolicy` all called `File.Delete` directly, which threw an unhandled
  `IOException` when the file was momentarily locked by another process (e.g. an antivirus
  real-time scan of a freshly-written `.exe`) instead of the OS releasing the handle in time.
  Added `FileHelper.DeleteFile` — retries on `IOException` before giving up — and used it at
  every `File.Delete` call site touching downloader-owned files. Tests (`FileHelperTest`)
  verify the retry succeeds once the lock clears and still throws when it never does; gated to
  Windows since POSIX allows unlinking open files (the sharing-violation premise doesn't apply
  on Linux/macOS). (86ae834) Follow-ups: widened the retry budget from ~300ms (too short for
  AV scans of large files — the report's file was a 771MB exe) to ~3.1s exponential backoff
  (6 attempts, 100→1600ms) (db1bc23); wrapped the final give-up `IOException` with a message
  explaining the lock is held by an external process (AV/other program) and how to resolve it,
  original exception preserved as `InnerException` (8d9d1d5). Framing agreed with Behzad: the
  lock itself is an OS/environment condition, not a library defect — the library's job is to
  tolerate transient locks and clearly attribute permanent ones. Explanatory comment posted:
  https://github.com/bezzad/Downloader/issues/239#issuecomment-5017226153

- [x] **Test-coverage increase** — 13 deterministic unit tests (`DownloadBuilderTest`,
  `RequestTest`, `SocketClientTest`, `RemoteFileResolverTest`); line coverage 88.73% → 90.21%,
  no production code touched, no bugs found. (035716f)

- [x] **Released v5.9.4** (tag `v5.9.4`, commit `7dc1d79`) — resume-after-failure bug fixes
  (Downloader.Desktop report: failed resume restarts from 0%). Four root causes fixed:
  1. `DownloadService.ShouldFallbackToSingleConnection` — gated the single-connection fallback
     with `Package.ReceivedBytesSize == 0` so a transient failure never wipes resumable progress.
  2. `Chunk.IsDownloadCompleted` — off-by-one (`Start+Position >= End` → `Position >= Length`);
     a chunk one byte short was skipped as complete while the incomplete-guard kept failing it,
     so downloads failed near 100% and could never resume.
  3. `ChunkDownloader.SetRequestRange` — `startOffset < End` → `<= End`; a chunk resuming with
     exactly one byte left did a full GET from offset 0 and corrupted its last byte.
  4. `ChunkHub.SetFileChunks` — rebuild chunks when `!IsSupportDownloadInRange` (stale multi-chunk
     layout against a no-range server corrupted the file).
  Tests: `IntegrationTests/ResumeAfterFailureTest.cs` (+ `UnitTests/ChunkTest.cs` boundary tests);
  each fix verified to fail pre-fix and pass post-fix. Full suite 515/515; all 3 OS CI legs green
  on develop and master before tagging. Followed the "green on develop → merge master → green →
  tag" flow. Note: earlier attempts bumped 5.9.2 and 5.9.3 (CI-failed, nothing published) —
  dangling `v5.9.2`/`v5.9.3` tags remain on the remote.

- [x] **Released v5.9.1** (issue #236 gzip-truncation fix) to **nuget.org**
  (https://www.nuget.org/packages/Downloader/5.9.1), **GitHub Packages**, and a **GitHub Release**
  with curated notes. Ran `scripts/release.sh 5.9.1` — the git mechanics (bump/merge/tag), XML-escaped
  notes, tag-run SHA matching, test gate, and "create release before pushing" ordering all worked
  live. **One live failure surfaced a real bug the audit missed:** with `DebugType=embedded` the
  `.snupkg` symbol package contains no `.pdb`, so nuget.org's symbol server rejects it with HTTP 400,
  which aborted the publish before the GitHub Packages push. Fixed by `IncludeSymbols=false` +
  `--no-symbols` on both pushes + dropping the `.snupkg` release asset (commit `9400dd6`, on develop
  and master). Completed the GitHub Packages publish via `workflow_dispatch` on master
  (nuget.org `--skip-duplicate`) and set the release notes. The main 5.9.1 package had already
  reached nuget.org before the failure, so no version was burned.
- [x] Hardened `scripts/release.sh` + `.github/workflows/release.yml` (audit fixes): `--no-symbols`
  on both feed pushes, XML-escaped release notes, GitHub Release created before the feed pushes,
  commit-SHA run matching in release.sh, and a CI test gate before publish.

- [x] Fix issue #236 (file truncated when a caller's HttpClient auto-decompresses gzip content):
  `SocketClient.GetFileSizeAsync`/`IsSupportDownloadInRange` now treat a non-identity
  `Content-Encoding` on the probe response as unknown size + no range support, routing such
  downloads through the existing single-connection/unknown-size path (issue #230) instead of
  chunking against the compressed byte count and truncating. Added `Issue236Test` +
  `DummyFileController.GetGzipCompressedFile` gzip test endpoint. Verified: new test passes.
  Branch `fix/issue-236-gzip-content-truncation` pushed, explanatory comment posted on the issue
  (https://github.com/bezzad/Downloader/issues/236#issuecomment-4929028719), merged into develop
  (94da811).
- [x] Added `scripts/release.sh` + `.github/workflows/release.yml` for the NuGet release process.
  Publishing (nuget.org + GitHub Packages) happens in CI via the tag-push-triggered workflow,
  since `NUGET_API_KEY`/`PACKAGE_TOKEN` live in GitHub Actions secrets, not a local shell —
  release.sh only does the version bump/merge/tag mechanics and then waits on the workflow +
  sets curated release notes. Modeled on `../Downloader.Desktop/scripts/release.sh` +
  `release.yml`. Not run yet — no version has been supplied to release. (fdabdba)

- [x] Set up cross-machine task tracking (PLAN.md, TASKS.md, CLAUDE.md workflow section) — committed on develop (e7e73aa)
- [x] Expose public file-metadata resolver — added `RemoteFileResolver` + `RemoteFileInfo` so consumers can fetch a remote file's name/size (and range support) without starting a download; wraps `SocketClient.SetRequestFileNameAsync`/`GetFileSizeAsync`. Tests in `RemoteFileResolverTest`. (4ac4d39)
- [x] Use the metadata concept internally (no duplication) — added canonical `SocketClient.GetFileInfoAsync` (name+size+range in one probe); `DownloadService.StartDownload` now consumes it instead of separate `GetFileSizeAsync`/`IsSupportDownloadInRange` calls; `RemoteFileResolver` delegates to it; exposed `IDownloadService.GetFileInfoAsync(url)`. 165 regression tests + new tests pass. (9d740df)
- [x] Document `RemoteFileResolver` in README (new "get file name and size without downloading" section + Key Features bullet) and left a self-prompt in the **Downloader.Desktop** repo (its PLAN.md/TASKS.md) to migrate the downloads grid to it — note: blocked there until a package release >5.8.1 ships the API. (71fd5b1)
- [x] Released **v5.9.0**: bumped version + PackageReleaseNotes (e205c1e), merged develop→master (3ed452f), tagged `v5.9.0`, created the GitHub Release with notes + assets, and published the NuGet package to **GitHub Packages** and **nuget.org** (https://www.nuget.org/packages/Downloader/5.9.0).
- [x] README: added the **Downloader Desktop** promo + screenshot at the top (2b25e07) and made the screenshot theme-aware via `<picture>` — `home-dark.png` in dark mode, `home-light.png` in light mode, light fallback (c18c3ae).

## Blocked/Failed

_(none)_

- [x] ~~Publish Downloader **5.9.0 to NuGet.org**~~ — RESOLVED: 5.9.0 is live on nuget.org
  (https://www.nuget.org/packages/Downloader/5.9.0). The earlier "no API key in this session" block
  is stale — going forward the CI `release.yml` publishes to nuget.org + GitHub Packages using the
  `NUGET_API_KEY`/`PACKAGE_TOKEN` Actions secrets, so the next `scripts/release.sh` run covers both
  feeds automatically.
