using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Threading;
using Unreal.Core.Contracts;

namespace Unreal.Core;

internal sealed class CompiledLinqCache
{
    private readonly ConcurrentDictionary<Type, Func<IProperty>> _compiledIPropertyBuilders = new();

    private readonly KeyList<Type, Func<INetFieldExportGroup>> _compiledBuilders = new();

    private int _runtimeCompiledFactoryCount;

    internal int TotalTypes => _compiledBuilders.Length;

    internal int RuntimeCompiledFactoryCount => Volatile.Read(ref _runtimeCompiledFactoryCount);

    internal int AddExportType(Type type)
    {
        if (_compiledBuilders.TryGetIndex(type, out var index))
        {
            return index;
        }

        var factory = GeneratedNetFieldMetadataRegistry.TryGetExportFactory(type, out var generatedFactory)
            ? generatedFactory
            : CreateRuntimeFunction<INetFieldExportGroup>(type);

        _compiledBuilders.Add(type, factory);

        return _compiledBuilders.Length - 1;
    }

    public INetFieldExportGroup CreateObject(int typeId) => _compiledBuilders[typeId]();

    public IProperty CreatePropertyObject(Type type)
    {
        var builder = _compiledIPropertyBuilders.GetOrAdd(type, t =>
            GeneratedNetFieldMetadataRegistry.TryGetPropertyFactory(t, out var generatedFactory)
                ? generatedFactory
                : CreateRuntimeFunction<IProperty>(t));
        return builder();
    }

    private Func<T> CreateRuntimeFunction<T>(Type type)
    {
        Interlocked.Increment(ref _runtimeCompiledFactoryCount);
        var block = Expression.Block(type, Expression.New(type));
        var builder = Expression.Lambda<Func<T>>(block).Compile();

        return builder;
    }
}
