## 1. Tests first (must fail on the current code)

- [x] 1.1 M2: `ThrottledStream` with 64 KB buffer and 16 KB / 1 KB reads → real speed near the limit.
- [x] 1.2 M14: a chunk read loop does not make a cancel source per read (unit test on the timeout source).

## 2. Fix

- [x] 2.1 M2: throttle after the read with the real count.
- [x] 2.2 M14: reuse the timeout source per attempt and guard debug logging.
- [x] 2.3 Count the actual buffer capacity retained by queued packets.
- [x] 2.4 Compare the old and new loops on Actions and choose the smallest useful buffer.

## 3. Finish

- [x] 3.1 README defaults and CHANGELOG.
- [x] 3.2 Build with 0 warnings; all tests green.

## 4. Review follow-up

- [x] 4.1 Record red and green Windows throughput at 10 and 20 MiB/s, idle and live cap changes.
- [x] 4.2 Cover partial, tiny, resumed, open-ended and live reads, including actual pool capacities.
- [x] 4.3 Check queue closure, ownership, cancellation and expired deadlines.
- [x] 4.4 Compare the current, cached and generated logging paths on Actions.
- [x] 4.5 Recheck the default and small transfers against the original library and report platform checks.
- [x] 4.6 Repay late wake-ups under load without a burst after idle or pause (red, then green).
