namespace FortniteReplayReader.Exceptions;

public sealed class PlayerEliminationException : Exception
{
    public PlayerEliminationException() : base()
    {
    }

    public PlayerEliminationException(string msg) : base(msg)
    {
    }

    public PlayerEliminationException(string msg, Exception exception) : base(msg, exception)
    {
    }
}
