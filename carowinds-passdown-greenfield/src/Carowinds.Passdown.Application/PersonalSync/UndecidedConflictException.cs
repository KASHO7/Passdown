namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>
/// A save was refused because it would have needed the one place where another version is already waiting for the user's decision.
/// Nothing was stored or replaced; the editor keeps its text and can save it once that conflict is decided.
/// </summary>
public sealed class UndecidedConflictException : Exception
{
    internal const string UserMessage =
        "Not saved yet: another version of this item is waiting for your decision. Your text is still here. "
        + "Open Settings, choose Review Conflicts under Personal Sync, decide that conflict, then save again.";

    public UndecidedConflictException()
        : base(UserMessage)
    {
    }

    public UndecidedConflictException(string message)
        : base(message)
    {
    }

    public UndecidedConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
