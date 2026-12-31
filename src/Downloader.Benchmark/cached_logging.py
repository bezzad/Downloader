"""Build the cached flag alternative in a disposable copy on the Actions runner."""
from pathlib import Path

for name in ("ChunkDownloader", "ConcurrentPacketBuffer"):
    path = Path("src/Downloader") / (name + ".cs")
    code = path.read_text()
    if name == "ChunkDownloader":
        code = code.replace("private readonly ILogger _logger;", "private readonly ILogger _logger;\n    private readonly bool _debug;")
        code = code.replace("_logger = logger ?? NullLogger.Instance;", "_logger = logger ?? NullLogger.Instance;\n        _debug = _logger.IsEnabled(LogLevel.Debug);")
    else:
        code = code.replace("private long _queuedBytes;", "private readonly bool _debug = logger?.IsEnabled(LogLevel.Debug) == true;\n    private long _queuedBytes;")

    for method, template in {
        "LogRead": "Read {ReadSize} bytes of the chunk {ChunkId} stream",
        "LogWrite": "Wrote {ReadSize} bytes in chunk {ChunkId}, position {ChunkPosition} of {ChunkLength}",
        "LogQueueSize": "Pausing writers with {QueuedBytes} bytes queued",
        "LogStop": "ConcurrentPacketBuffer: stop writing new items to the list by blocking writer threads",
        "LogResume": "ConcurrentPacketBuffer: resume writing new item to the list",
    }.items():
        if method + "(_logger" in code:
            code = code.replace(method + "(_logger", f'if (_debug) _logger.LogDebug("{template}"')
    assert "if (_debug)" in code and "readonly bool _debug" in code
    path.write_text(code)
