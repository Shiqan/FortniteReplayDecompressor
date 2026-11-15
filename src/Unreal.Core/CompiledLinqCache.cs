using System.Collections.Concurrent;
using System.Linq.Expressions;
using Unreal.Core.Contracts;

namespace Unreal.Core;

internal sealed class CompiledLinqCache
{
    private readonly ConcurrentDictionary<Type, Func<IProperty>> _compiledIPropertyBuilders = new();

    private readonly KeyList<Type, Func<INetFieldExportGroup>> _compiledBuilders = new();

    internal int TotalTypes => _compiledBuilders.Length;

    internal int AddExportType(Type type)
    {
        if (_compiledBuilders.TryGetIndex(type, out var index))
        {
            return index;
        }

        _compiledBuilders.Add(type, CreateFunction<INetFieldExportGroup>(type));

        return _compiledBuilders.Length - 1;
    }

    public INetFieldExportGroup CreateObject(int typeId) => _compiledBuilders[typeId]();

    public IProperty CreatePropertyObject(Type type)
    {
        var builder = _compiledIPropertyBuilders.GetOrAdd(type, static t => CreateFunction<IProperty>(t));
        return builder();
    }

    private static Func<T> CreateFunction<T>(Type type)
    {
        var block = Expression.Block(type, Expression.New(type));
        var builder = Expression.Lambda<Func<T>>(block).Compile();

        return builder;
    }
}
