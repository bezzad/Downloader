## ADDED Requirements

### Requirement: The throttle counts real bytes
The speed limit SHALL be applied on the bytes really read, not on the buffer size.

#### Scenario: Big buffer, small reads
- **WHEN** the buffer is 64 KB, each read returns 16 KB and the limit is 256 KB/s
- **THEN** the real speed is close to 256 KB/s

### Requirement: The read loop is cheap
A chunk SHALL reuse one cancel source for its read timeouts, and SHALL not build debug log messages
when debug logging is off.

#### Scenario: Many reads
- **WHEN** a chunk makes many reads
- **THEN** no new cancel source is made per read

### Requirement: Limit accuracy across timer ticks
A limited read SHALL account for actual bytes across scheduler delays. A late wake-up from the
limiter's own delay SHALL be repaid, up to one second. Any other gap of more than 50 ms SHALL leave
at most 50 ms of credit. A new cap SHALL apply to the next read.

#### Scenario: Busy computer
- **WHEN** every limiter delay ends 400 ms too late
- **THEN** the average speed stays at the limit and never passes it

#### Scenario: Pause after a late wake-up
- **WHEN** the download pauses for ten seconds after a late wake-up
- **THEN** it resumes with at most 50 ms of credit

#### Scenario: In-flight reduction
- **WHEN** a caller lowers the cap to 1 KiB/s while a 32 KiB read is in flight
- **THEN** the current block finishes at its original limit and the next request is at most 1 KiB

### Requirement: Bound the rental and the read
A known chunk SHALL use the smaller of the remaining length and the configured maximum for
both the rental request and the read slice. An open-ended chunk SHALL use the maximum until EOF.

#### Scenario: Last byte after resume
- **WHEN** one byte remains in the chunk
- **THEN** request one byte, report it once and stop without a zero-length read
