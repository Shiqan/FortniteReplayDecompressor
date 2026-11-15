namespace Unreal.Core.Exceptions;

public sealed class MalformedPacketException : Exception
{
    public MalformedPacketException() : base() { }
    public MalformedPacketException(string message) : base(message) { }
    public MalformedPacketException(string message, Exception innerException) : base(message, innerException) { }
}
