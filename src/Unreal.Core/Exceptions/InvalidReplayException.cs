namespace Unreal.Core.Exceptions;

public sealed class InvalidReplayException : Exception
{
    public InvalidReplayException() : base() { }
    public InvalidReplayException(string message) : base(message) { }
    public InvalidReplayException(string message, Exception innerException) : base(message, innerException) { }
}
