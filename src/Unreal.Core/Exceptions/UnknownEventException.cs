namespace Unreal.Core.Exceptions;

public sealed class UnknownEventException : Exception
{
    public UnknownEventException() : base() { }
    public UnknownEventException(string message) : base(message) { }
    public UnknownEventException(string message, Exception innerException) : base(message, innerException) { }
}
