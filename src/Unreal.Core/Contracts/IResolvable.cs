namespace Unreal.Core.Contracts;

/// <summary>
/// Interface to indicate that property can be resolved using <see cref="INetGuidCache"/>.
/// </summary>
public interface IResolvable
{
    void Resolve(INetGuidCache cache);
}
