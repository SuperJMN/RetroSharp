namespace RetroSharp.AI.Host;

/// <summary>Base exception for all <c>RetroSharp.AI.Host</c> errors.</summary>
public abstract class AIHostException : Exception
{
    protected AIHostException(string message)
        : base(message)
    {
    }

    protected AIHostException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Raised when a game manifest or Tiled asset cannot be parsed or fails schema validation.</summary>
public sealed class AIManifestException : AIHostException
{
    public AIManifestException(string message)
        : base(message)
    {
    }

    public AIManifestException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Raised when persistent episodic memory storage fails to read, parse, or write its JSON file.</summary>
public sealed class AIMemoryStoreException : AIHostException
{
    public AIMemoryStoreException(string message)
        : base(message)
    {
    }

    public AIMemoryStoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Raised when an emulator RAM transport fails to communicate, receives an invalid reply, or reads what the console
/// refuses (<see cref="Refusal"/>).
/// </summary>
public sealed class AITransportException : AIHostException
{
    public AITransportException(string message)
        : base(message)
    {
    }

    public AITransportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AITransportException(string message, AIBusRefusal refusal)
        : base(message)
    {
        Refusal = refusal ?? throw new ArgumentNullException(nameof(refusal));
    }

    /// <summary>
    /// The console's refusal of the read, as it answered it: its core holds no such memory, as a core of another target
    /// does (<see cref="AIConsole"/> then recognizes its game again). Null when the console did not answer in time or gave
    /// no answer to the read.
    /// </summary>
    public AIBusRefusal? Refusal { get; }
}

/// <summary>Structured reason a live ROM mailbox header failed verification against the manifest.</summary>
public enum AIProtocolMismatchKind
{
    MagicMismatch,
    ProtocolVersionMismatch,
    BuildIdMismatch,
    UiFeatureNotDeclared,
}

/// <summary>Raised when the live emulator mailbox violates the declared protocol or header contract.</summary>
public sealed class AIProtocolException : AIHostException
{
    public AIProtocolException(AIProtocolMismatchKind mismatchKind, string message)
        : base(message)
    {
        MismatchKind = mismatchKind;
    }

    public AIProtocolMismatchKind MismatchKind { get; }
}

/// <summary>
/// Raised when a client sends the game a command while it is not running: its tick has stopped
/// (<see cref="AIGameSession.TickFrozen"/>), as in a crashed emulator or a debugger's pause.
/// </summary>
public sealed class AIGameNotRunningException : AIHostException
{
    public AIGameNotRunningException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Raised when a client asks for the console's game while the console serves none (<see cref="AIConsole.Game"/>): the
/// message says what the console's last recognition read (<see cref="AIConsole.Recognition"/>).
/// </summary>
public sealed class AIGameNotRecognizedException : AIHostException
{
    public AIGameNotRecognizedException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Raised when the console stops serving the game a client's call was made on, because it runs another game of the
/// catalog (<see cref="AIConsoleGame.Ended"/>).
/// </summary>
public sealed class AIGameChangedException : AIHostException
{
    public AIGameChangedException(string message)
        : base(message)
    {
    }
}

/// <summary>Raised when an action invocation references an unknown tool or invalid argument values.</summary>
public sealed class AIActionValidationException : AIHostException
{
    public AIActionValidationException(string message)
        : base(message)
    {
    }
}

/// <summary>Raised when host or MCP configuration (such as role scoping or tool naming) is invalid.</summary>
public sealed class AIConfigurationException : AIHostException
{
    public AIConfigurationException(string message)
        : base(message)
    {
    }

    public AIConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
