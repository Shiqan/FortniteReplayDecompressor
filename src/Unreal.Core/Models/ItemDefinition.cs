using Unreal.Core.Contracts;

namespace Unreal.Core.Models;

/// <summary>
/// Just a wrapper class for <see cref="NetworkGUID"/>
/// </summary>
public sealed class ItemDefinition : NetworkGUID, IResolvable
{
    public string? Name { get; set; }

    public void Resolve(INetGuidCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);

        if (IsValid() && cache.TryGetPathName(Value, out var name))
        {
            Name = name;
        }
    }
}
