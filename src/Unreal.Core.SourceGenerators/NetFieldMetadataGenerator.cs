using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Unreal.Core.SourceGenerators;

[Generator(LanguageNames.CSharp)]
public sealed class NetFieldMetadataGenerator : IIncrementalGenerator
{
    private const string RegistryMetadataName = "Unreal.Core.GeneratedNetFieldMetadataRegistry";
    private const string ExportGroupInterfaceName = "Unreal.Core.Contracts.INetFieldExportGroup";
    private const string PropertyInterfaceName = "Unreal.Core.Contracts.IProperty";
    private const string GroupAttrName = "Unreal.Core.Attributes.NetFieldExportGroupAttribute";
    private const string GroupPrefixAttrName = "Unreal.Core.Attributes.NetFieldExportGroupPrefixAttribute";
    private const string SubGroupAttrName = "Unreal.Core.Attributes.NetFieldExportSubGroupAttribute";
    private const string ClassNetCacheAttrName = "Unreal.Core.Attributes.NetFieldExportClassNetCacheAttribute";
    private const string PlayerControllerAttrName = "Unreal.Core.Attributes.PlayerControllerAttribute";
    private const string NetFieldExportAttrName = "Unreal.Core.Attributes.NetFieldExportAttribute";
    private const string NetFieldExportHandleAttrName = "Unreal.Core.Attributes.NetFieldExportHandleAttribute";
    private const string NetFieldExportRpcAttrName = "Unreal.Core.Attributes.NetFieldExportRPCAttribute";
    private const string RepMovementAttrName = "Unreal.Core.Attributes.RepMovementAttribute";

    private const int DefaultParseModeNormal = 2; // ParseMode.Normal
    private const int DefaultVectorQuantizationRoundTwoDecimals = 2; // VectorQuantization.RoundTwoDecimals
    private const int DefaultRotatorQuantizationByteComponents = 0; // RotatorQuantization.ByteComponents
    private const int DefaultVectorQuantizationRoundWholeNumber = 0; // VectorQuantization.RoundWholeNumber

    private static readonly SymbolDisplayFormat s_fullyQualifiedFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat s_typeOfFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions &
            ~SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsCandidateTypeSyntax(node),
                transform: static (ctx, ct) => TransformCandidate(ctx, ct))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!);

        var compilationAndCandidates = context.CompilationProvider.Combine(candidates.Collect());

        context.RegisterSourceOutput(compilationAndCandidates, static (spc, pair) =>
        {
            var (compilation, models) = pair;
            if (models.IsDefaultOrEmpty)
            {
                return;
            }

            if (compilation.GetTypeByMetadataName(RegistryMetadataName) is null)
            {
                return;
            }

            // Deduplicate partial declarations of the same type and sort deterministically.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var unique = new List<TypeModel>(models.Length);
            foreach (var model in models)
            {
                if (seen.Add(model.TypeName))
                {
                    unique.Add(model);
                }
            }

            if (unique.Count == 0)
            {
                return;
            }

            unique.Sort(static (a, b) => string.CompareOrdinal(a.TypeName, b.TypeName));

            var source = EmitSource(compilation.AssemblyName ?? "Assembly", unique);
            spc.AddSource("NetFieldMetadata.g.cs", SourceText.From(source, Encoding.UTF8));
        });
    }

    private static bool IsCandidateTypeSyntax(SyntaxNode node) =>
        node is TypeDeclarationSyntax tds and (ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax) &&
        (tds.AttributeLists.Count > 0 || tds.BaseList is not null);

    private static TypeModel? TransformCandidate(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (context.Node is not TypeDeclarationSyntax syntax)
        {
            return null;
        }

        if (context.SemanticModel.GetDeclaredSymbol(syntax, cancellationToken) is not INamedTypeSymbol symbol)
        {
            return null;
        }

        if (symbol.TypeKind is not (TypeKind.Class or TypeKind.Struct) ||
            symbol.IsAbstract ||
            symbol.IsStatic ||
            symbol.IsGenericType ||
            symbol.IsRefLikeType)
        {
            return null;
        }

        if (!SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, context.SemanticModel.Compilation.Assembly))
        {
            return null;
        }

        if (!IsAccessibleFromAssembly(symbol))
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;
        var exportGroupInterface = compilation.GetTypeByMetadataName(ExportGroupInterfaceName);
        var propertyInterface = compilation.GetTypeByMetadataName(PropertyInterfaceName);
        if (exportGroupInterface is null || propertyInterface is null)
        {
            return null;
        }

        var groupAttr = FindAttribute(symbol, GroupAttrName);
        var groupPrefixAttr = FindAttribute(symbol, GroupPrefixAttrName);
        var subGroupAttr = FindAttribute(symbol, SubGroupAttrName);
        var classNetCacheAttr = FindAttribute(symbol, ClassNetCacheAttrName);
        var playerControllerAttr = FindAttribute(symbol, PlayerControllerAttrName);

        var implementsExportGroup = ImplementsInterface(symbol, exportGroupInterface);
        var implementsProperty = ImplementsInterface(symbol, propertyInterface);

        if (groupAttr is null &&
            groupPrefixAttr is null &&
            subGroupAttr is null &&
            classNetCacheAttr is null &&
            playerControllerAttr is null &&
            !implementsExportGroup &&
            !implementsProperty)
        {
            return null;
        }

        var hasAccessibleParameterlessCtor = HasAccessibleParameterlessConstructor(symbol);
        var canEmitExportFactory = implementsExportGroup && hasAccessibleParameterlessCtor;
        var canEmitPropertyFactory = implementsProperty && hasAccessibleParameterlessCtor;

        string? groupPath = null;
        var groupMinimalParseMode = DefaultParseModeNormal;
        if (groupAttr is not null)
        {
            groupPath = GetStringArg(groupAttr, 0, "Path");
            groupMinimalParseMode = GetIntArg(groupAttr, 1, "MinimalParseMode", DefaultParseModeNormal);
        }

        string? groupPrefix = null;
        var groupPrefixMinimalParseMode = DefaultParseModeNormal;
        if (groupPrefixAttr is not null)
        {
            groupPrefix = GetStringArg(groupPrefixAttr, 0, "Prefix");
            groupPrefixMinimalParseMode = GetIntArg(groupPrefixAttr, 1, "MinimalParseMode", DefaultParseModeNormal);
        }

        string? subGroupPath = null;
        var subGroupMinimalParseMode = DefaultParseModeNormal;
        if (subGroupAttr is not null)
        {
            subGroupPath = GetStringArg(subGroupAttr, 0, "Path");
            subGroupMinimalParseMode = GetIntArg(subGroupAttr, 1, "MinimalParseMode", DefaultParseModeNormal);
        }

        string? classNetCachePath = null;
        var classNetCacheMinimalParseMode = DefaultParseModeNormal;
        if (classNetCacheAttr is not null)
        {
            classNetCachePath = GetStringArg(classNetCacheAttr, 0, "Path");
            classNetCacheMinimalParseMode = GetIntArg(classNetCacheAttr, 1, "MinimalParseMode", DefaultParseModeNormal);
        }

        var playerControllerPath = playerControllerAttr is not null
            ? GetStringArg(playerControllerAttr, 0, "Path")
            : null;

        var properties = new List<PropertyModel>();
        var rpcProperties = new List<RpcPropertyModel>();
        var overridden = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        var canDirectSetOnTarget = implementsExportGroup && symbol.TypeKind == TypeKind.Class;

        for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol prop ||
                    prop.IsStatic ||
                    prop.IsIndexer ||
                    prop.DeclaredAccessibility != Accessibility.Public)
                {
                    continue;
                }

                if (overridden.Contains(prop))
                {
                    continue;
                }

                if (prop.IsOverride && prop.OverriddenProperty is not null)
                {
                    overridden.Add(prop.OverriddenProperty);
                }

                var exportAttr = FindAttribute(prop, NetFieldExportAttrName);
                var handleAttr = FindAttribute(prop, NetFieldExportHandleAttrName);
                var rpcAttr = FindAttribute(prop, NetFieldExportRpcAttrName);

                if (exportAttr is not null || handleAttr is not null)
                {
                    var isHandle = exportAttr is null;
                    var primaryAttr = exportAttr ?? handleAttr!;

                    string? exportName = null;
                    uint handle = 0;
                    int repLayoutType;
                    int? minimalParseMode = null;

                    if (!isHandle)
                    {
                        exportName = GetStringArg(primaryAttr, 0, "Name");
                        repLayoutType = GetIntArg(primaryAttr, 1, "Type", 0);
                        if (primaryAttr.ConstructorArguments.Length >= 3 &&
                            TryGetIntValue(primaryAttr.ConstructorArguments[2], out var modeArg))
                        {
                            minimalParseMode = modeArg;
                        }
                        if (TryGetNamedInt(primaryAttr, "MinimalParseMode", out var namedMode))
                        {
                            minimalParseMode = namedMode;
                        }
                    }
                    else
                    {
                        handle = GetUIntArg(primaryAttr, 0, "Handle");
                        repLayoutType = GetIntArg(primaryAttr, 1, "Type", 0);
                        if (primaryAttr.ConstructorArguments.Length >= 3 &&
                            TryGetIntValue(primaryAttr.ConstructorArguments[2], out var modeArg))
                        {
                            minimalParseMode = modeArg;
                        }
                        if (TryGetNamedInt(primaryAttr, "MinimalParseMode", out var namedMode))
                        {
                            minimalParseMode = namedMode;
                        }
                    }

                    var movementAttr = FindAttribute(prop, RepMovementAttrName);
                    var hasRepMovement = movementAttr is not null;
                    var locQuant = movementAttr is not null
                        ? GetIntArg(movementAttr, 0, "LocationQuantizationLevel", DefaultVectorQuantizationRoundTwoDecimals)
                        : DefaultVectorQuantizationRoundTwoDecimals;
                    var rotQuant = movementAttr is not null
                        ? GetIntArg(movementAttr, 1, "RotationQuantizationLevel", DefaultRotatorQuantizationByteComponents)
                        : DefaultRotatorQuantizationByteComponents;
                    var velQuant = movementAttr is not null
                        ? GetIntArg(movementAttr, 2, "VelocityQuantizationLevel", DefaultVectorQuantizationRoundWholeNumber)
                        : DefaultVectorQuantizationRoundWholeNumber;

                    string? arrayElementTypeName = null;
                    if (prop.Type is IArrayTypeSymbol arrayType &&
                        arrayType.ElementType is INamedTypeSymbol elementSymbol &&
                        !elementSymbol.IsAbstract &&
                        !elementSymbol.IsGenericType &&
                        IsAccessibleFromAssembly(elementSymbol) &&
                        ImplementsInterface(elementSymbol, exportGroupInterface))
                    {
                        arrayElementTypeName = elementSymbol.ToDisplayString(s_typeOfFormat);
                    }

                    var defaultKind = DefaultValueKind.Null;
                    var enumMaxDefault = 0;
                    if (prop.Type.TypeKind == TypeKind.Enum && prop.Type is INamedTypeSymbol enumSymbol)
                    {
                        if (TryGetEnumMaxInt(enumSymbol, out var maxVal))
                        {
                            defaultKind = DefaultValueKind.EnumMaxInt;
                            enumMaxDefault = maxVal;
                        }
                    }
                    else if (prop.Type.IsValueType &&
                             prop.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                    {
                        defaultKind = DefaultValueKind.DefaultStruct;
                    }

                    var canSet = canDirectSetOnTarget &&
                                 prop.SetMethod is not null &&
                                 !prop.SetMethod.IsInitOnly &&
                                 prop.SetMethod.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

                    var isNullableEnum = prop.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                                         prop.Type is INamedTypeSymbol nt &&
                                         nt.TypeArguments.Length == 1 &&
                                         nt.TypeArguments[0].TypeKind == TypeKind.Enum;

                    var nullableEnumUnderlyingName = isNullableEnum && prop.Type is INamedTypeSymbol nt2
                        ? nt2.TypeArguments[0].ToDisplayString(s_typeOfFormat)
                        : null;

                    var (readExpr, readIsReference) = canSet
                        ? GetReadExpression(prop.Type, repLayoutType, hasRepMovement, locQuant, rotQuant, velQuant)
                        : (null, false);

                    properties.Add(new PropertyModel(
                        PropertyName: prop.Name,
                        PropertyTypeName: prop.Type.ToDisplayString(s_typeOfFormat),
                        PropertyTypeNullableName: prop.Type.ToDisplayString(s_fullyQualifiedFormat),
                        IsHandle: isHandle,
                        ExportName: exportName,
                        Handle: handle,
                        RepLayoutType: repLayoutType,
                        MinimalParseMode: minimalParseMode,
                        HasRepMovement: hasRepMovement,
                        LocationQuantizationLevel: locQuant,
                        RotationQuantizationLevel: rotQuant,
                        VelocityQuantizationLevel: velQuant,
                        ArrayElementTypeName: arrayElementTypeName,
                        DefaultKind: defaultKind,
                        EnumMaxDefault: enumMaxDefault,
                        CanSetDirectly: canSet,
                        NullableEnumUnderlyingName: nullableEnumUnderlyingName,
                        ReadExpression: readExpr,
                        ReadIsReference: readIsReference));
                }

                if (rpcAttr is not null)
                {
                    var name = GetStringArg(rpcAttr, 0, "Name") ?? string.Empty;
                    var pathName = GetStringArg(rpcAttr, 1, "PathName") ?? string.Empty;
                    var isFunction = GetBoolArg(rpcAttr, 2, "IsFunction", false);
                    var enableChecksum = GetBoolArg(rpcAttr, 3, "EnablePropertyChecksum", true);
                    var customStruct = GetBoolArg(rpcAttr, 4, "CustomStruct", false);

                    rpcProperties.Add(new RpcPropertyModel(
                        PropertyName: prop.Name,
                        PropertyTypeName: prop.Type.ToDisplayString(s_typeOfFormat),
                        Name: name,
                        PathName: pathName,
                        EnablePropertyChecksum: enableChecksum,
                        IsFunction: isFunction,
                        IsCustomStruct: customStruct));
                }
            }
        }

        return new TypeModel(
            TypeName: symbol.ToDisplayString(s_typeOfFormat),
            CanEmitExportFactory: canEmitExportFactory,
            CanEmitPropertyFactory: canEmitPropertyFactory,
            GroupPath: groupPath,
            GroupMinimalParseMode: groupMinimalParseMode,
            GroupPrefix: groupPrefix,
            GroupPrefixMinimalParseMode: groupPrefixMinimalParseMode,
            SubGroupPath: subGroupPath,
            SubGroupMinimalParseMode: subGroupMinimalParseMode,
            ClassNetCachePath: classNetCachePath,
            ClassNetCacheMinimalParseMode: classNetCacheMinimalParseMode,
            PlayerControllerPath: playerControllerPath,
            Properties: new EquatableArray<PropertyModel>(properties.ToArray()),
            RpcProperties: new EquatableArray<RpcPropertyModel>(rpcProperties.ToArray()));
    }

    private static bool IsAccessibleFromAssembly(INamedTypeSymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasAccessibleParameterlessConstructor(INamedTypeSymbol symbol)
    {
        if (symbol.TypeKind == TypeKind.Struct)
        {
            return true;
        }

        foreach (var ctor in symbol.InstanceConstructors)
        {
            if (ctor.Parameters.Length == 0 &&
                ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)
            {
                return !HasRequiredMembers(symbol);
            }
        }

        return false;
    }

    private static bool HasRequiredMembers(INamedTypeSymbol symbol)
    {
        for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ImplementsInterface(INamedTypeSymbol symbol, INamedTypeSymbol targetInterface)
    {
        foreach (var iface in symbol.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface, targetInterface))
            {
                return true;
            }
        }

        return false;
    }

    private static AttributeData? FindAttribute(ISymbol symbol, string metadataName)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == metadataName)
            {
                return attr;
            }
        }

        return null;
    }

    private static string? GetStringArg(AttributeData attr, int index, string namedArg)
    {
        if (attr.ConstructorArguments.Length > index && attr.ConstructorArguments[index].Value is string s)
        {
            return s;
        }

        foreach (var named in attr.NamedArguments)
        {
            if (named.Key == namedArg && named.Value.Value is string ns)
            {
                return ns;
            }
        }

        return null;
    }

    private static int GetIntArg(AttributeData attr, int index, string namedArg, int defaultValue)
    {
        var result = defaultValue;
        if (attr.ConstructorArguments.Length > index && TryGetIntValue(attr.ConstructorArguments[index], out var posVal))
        {
            result = posVal;
        }

        if (TryGetNamedInt(attr, namedArg, out var namedVal))
        {
            result = namedVal;
        }

        return result;
    }

    private static uint GetUIntArg(AttributeData attr, int index, string namedArg)
    {
        uint result = 0;
        if (attr.ConstructorArguments.Length > index && attr.ConstructorArguments[index].Value is not null)
        {
            result = Convert.ToUInt32(attr.ConstructorArguments[index].Value, CultureInfo.InvariantCulture);
        }

        foreach (var named in attr.NamedArguments)
        {
            if (named.Key == namedArg && named.Value.Value is not null)
            {
                result = Convert.ToUInt32(named.Value.Value, CultureInfo.InvariantCulture);
            }
        }

        return result;
    }

    private static bool GetBoolArg(AttributeData attr, int index, string namedArg, bool defaultValue)
    {
        var result = defaultValue;
        if (attr.ConstructorArguments.Length > index && attr.ConstructorArguments[index].Value is bool b)
        {
            result = b;
        }

        foreach (var named in attr.NamedArguments)
        {
            if (named.Key == namedArg && named.Value.Value is bool nb)
            {
                result = nb;
            }
        }

        return result;
    }

    private static bool TryGetNamedInt(AttributeData attr, string namedArg, out int value)
    {
        foreach (var named in attr.NamedArguments)
        {
            if (named.Key == namedArg && TryGetIntValue(named.Value, out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static bool TryGetIntValue(TypedConstant constant, out int value)
    {
        if (constant.Value is null)
        {
            value = 0;
            return false;
        }

        try
        {
            value = Convert.ToInt32(constant.Value, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            value = 0;
            return false;
        }
    }

    private static bool TryGetEnumMaxInt(INamedTypeSymbol enumSymbol, out int maxValue)
    {
        var found = false;
        maxValue = int.MinValue;

        foreach (var member in enumSymbol.GetMembers())
        {
            if (member is IFieldSymbol { HasConstantValue: true, ConstantValue: not null } field)
            {
                try
                {
                    var val = Convert.ToInt32(field.ConstantValue, CultureInfo.InvariantCulture);
                    if (!found || val > maxValue)
                    {
                        maxValue = val;
                        found = true;
                    }
                }
                catch
                {
                    return false;
                }
            }
        }

        return found;
    }

    private static (string? Expression, bool IsReference) GetReadExpression(
        ITypeSymbol propertyType,
        int repLayoutType,
        bool hasRepMovement,
        int locQuant,
        int rotQuant,
        int velQuant)
    {
        var targetType = propertyType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                         propertyType is INamedTypeSymbol nullableSymbol &&
                         nullableSymbol.TypeArguments.Length == 1
            ? nullableSymbol.TypeArguments[0]
            : propertyType;

        var typeName = targetType.ToDisplayString(s_typeOfFormat);

        switch (repLayoutType)
        {
            case 3: // PropertyBool
                return targetType.SpecialType == SpecialType.System_Boolean ? ("reader.SerializePropertyBool()", false) : (null, false);
            case 21: // PropertyNativeBool
                return targetType.SpecialType == SpecialType.System_Boolean ? ("reader.SerializePropertyNativeBool()", false) : (null, false);
            case 4: // PropertyFloat
                return targetType.SpecialType == SpecialType.System_Single ? ("reader.SerializePropertyFloat()", false) : (null, false);
            case 94: // PropertyDouble
                return targetType.SpecialType == SpecialType.System_Double ? ("reader.SerializePropertyDouble()", false) : (null, false);
            case 5: // PropertyInt
                return targetType.SpecialType == SpecialType.System_Int32 ? ("reader.ReadInt32()", false) : (null, false);
            case 96: // PropertyInt16
                return targetType.SpecialType == SpecialType.System_Int16 ? ("reader.ReadInt16()", false) : (null, false);
            case 97: // PropertyUInt16
                return targetType.SpecialType == SpecialType.System_UInt16 ? ("reader.ReadUInt16()", false) : (null, false);
            case 9: // PropertyUInt32
                return targetType.SpecialType == SpecialType.System_UInt32 ? ("reader.ReadUInt32()", false) : (null, false);
            case 8: // PropertyObject
            case 23: // PropertyWeakObject
            case 24: // PropertyInterface
                return targetType.SpecialType == SpecialType.System_UInt32 ? ("reader.SerializePropertyObject()", false) : (null, false);
            case 20: // PropertyUInt64
                return targetType.SpecialType == SpecialType.System_UInt64 ? ("reader.ReadUInt64()", false) : (null, false);
            case 6: // PropertyByte
                return targetType.SpecialType == SpecialType.System_Byte ? ("reader.ReadByte()", false) : (null, false);
            case 99: // Enum
                return targetType.TypeKind == TypeKind.Enum ? ($"({typeName})reader.SerializePropertyEnum()", false) : (null, false);
            case 15: // RepMovement
                if (typeName != "global::Unreal.Core.Models.FRepMovement")
                {
                    return (null, false);
                }

                if (hasRepMovement)
                {
                    return (
                        $"reader.SerializeRepMovement((global::Unreal.Core.Models.Enums.VectorQuantization){locQuant}, (global::Unreal.Core.Models.Enums.RotatorQuantization){rotQuant}, (global::Unreal.Core.Models.Enums.VectorQuantization){velQuant})",
                        false);
                }

                return ("reader.SerializeDefaultRepMovement()", false);
            case 7: // PropertyName
                return targetType.SpecialType == SpecialType.System_String ? ("reader.SerializePropertyName()", true) : (null, false);
            case 14: // PropertyNetId
                return targetType.SpecialType == SpecialType.System_String ? ("reader.SerializePropertyNetId()", true) : (null, false);
            case 19: // PropertyString
                return targetType.SpecialType == SpecialType.System_String ? ("reader.SerializePropertyString()", true) : (null, false);
            case 10: // PropertyVector
                return typeName == "global::Unreal.Core.Models.FVector" ? ("reader.SerializePropertyVector()", true) : (null, false);
            case 17: // PropertyVector10
                return typeName == "global::Unreal.Core.Models.FVector" ? ("reader.SerializePropertyVector10()", true) : (null, false);
            case 13: // PropertyVector100
                return typeName == "global::Unreal.Core.Models.FVector" ? ("reader.SerializePropertyVector100()", true) : (null, false);
            case 16: // PropertyVectorNormal
                return typeName == "global::Unreal.Core.Models.FVector" ? ("reader.SerializePropertyVectorNormal()", true) : (null, false);
            case 18: // PropertyVectorQ
                return typeName == "global::Unreal.Core.Models.FVector" ? ("reader.SerializePropertyQuantizedVector((global::Unreal.Core.Models.Enums.VectorQuantization)0)", true) : (null, false);
            case 11: // PropertyRotator
                return typeName == "global::Unreal.Core.Models.FRotator" ? ("reader.SerializePropertyRotator()", true) : (null, false);
            case 95: // PropertyVector2D
                return typeName == "global::Unreal.Core.Models.FVector2D" ? ("reader.SerializePropertyVector2D()", true) : (null, false);
            case 98: // PropertyQuat
                return typeName == "global::Unreal.Core.Models.FQuat" ? ("reader.SerializePropertyQuat()", true) : (null, false);
            case 12: // PropertyPlane
                return typeName == "global::Unreal.Core.Models.FPlane" ? ("reader.SerializePropertyPlane()", true) : (null, false);
            default:
                return (null, false);
        }
    }

    private static string EmitSource(string assemblyName, List<TypeModel> types)
    {
        var sanitized = SanitizeIdentifier(assemblyName);
        var sb = new StringBuilder(16 * 1024);

        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace Unreal.Core.Generated;");
        sb.AppendLine();
        sb.Append("internal static class __NetFieldMetadataInitializer_").AppendLine(sanitized);
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("    internal static void Initialize()");
        sb.AppendLine("    {");
        const int chunkSize = 25;
        var chunkCount = (types.Count + chunkSize - 1) / chunkSize;
        for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            sb.Append("        RegisterChunk_").Append(chunkIndex).AppendLine("();");
        }
        sb.AppendLine("    }");

        for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            sb.AppendLine();
            sb.Append("    private static void RegisterChunk_").Append(chunkIndex).AppendLine("()");
            sb.AppendLine("    {");
            sb.AppendLine("        global::Unreal.Core.GeneratedNetFieldMetadataRegistry.Register(");
            sb.AppendLine("        [");

            var end = Math.Min(types.Count, (chunkIndex + 1) * chunkSize);
            for (var typeIdx = chunkIndex * chunkSize; typeIdx < end; typeIdx++)
            {
                var type = types[typeIdx];
            sb.AppendLine("            new global::Unreal.Core.GeneratedNetFieldTypeMetadata(");
            sb.Append("                type: typeof(").Append(type.TypeName).AppendLine("),");
            sb.Append("                exportFactory: ").Append(type.CanEmitExportFactory ? $"static () => new {type.TypeName}()" : "null").AppendLine(",");
            sb.Append("                propertyFactory: ").Append(type.CanEmitPropertyFactory ? $"static () => new {type.TypeName}()" : "null").AppendLine(",");
            sb.Append("                groupPath: ").Append(FormatStringOrNull(type.GroupPath)).AppendLine(",");
            sb.Append("                groupMinimalParseMode: (global::Unreal.Core.Models.Enums.ParseMode)").Append(type.GroupMinimalParseMode).AppendLine(",");
            sb.Append("                groupPrefix: ").Append(FormatStringOrNull(type.GroupPrefix)).AppendLine(",");
            sb.Append("                groupPrefixMinimalParseMode: (global::Unreal.Core.Models.Enums.ParseMode)").Append(type.GroupPrefixMinimalParseMode).AppendLine(",");
            sb.Append("                subGroupPath: ").Append(FormatStringOrNull(type.SubGroupPath)).AppendLine(",");
            sb.Append("                subGroupMinimalParseMode: (global::Unreal.Core.Models.Enums.ParseMode)").Append(type.SubGroupMinimalParseMode).AppendLine(",");
            sb.Append("                classNetCachePath: ").Append(FormatStringOrNull(type.ClassNetCachePath)).AppendLine(",");
            sb.Append("                classNetCacheMinimalParseMode: (global::Unreal.Core.Models.Enums.ParseMode)").Append(type.ClassNetCacheMinimalParseMode).AppendLine(",");
            sb.Append("                playerControllerPath: ").Append(FormatStringOrNull(type.PlayerControllerPath)).AppendLine(",");

            if (type.Properties.Count == 0)
            {
                sb.AppendLine("                properties: [],");
            }
            else
            {
                sb.AppendLine("                properties:");
                sb.AppendLine("                [");
                foreach (var prop in type.Properties)
                {
                    sb.AppendLine("                    new global::Unreal.Core.GeneratedNetFieldPropertyMetadata(");
                    sb.Append("                        propertyName: ").Append(FormatString(prop.PropertyName)).AppendLine(",");
                    sb.Append("                        propertyType: typeof(").Append(prop.PropertyTypeName).AppendLine("),");
                    sb.Append("                        isHandle: ").Append(prop.IsHandle ? "true" : "false").AppendLine(",");
                    sb.Append("                        exportName: ").Append(FormatStringOrNull(prop.ExportName)).AppendLine(",");
                    sb.Append("                        handle: ").Append(prop.Handle.ToString(CultureInfo.InvariantCulture)).AppendLine("u,");
                    sb.Append("                        repLayoutType: (global::Unreal.Core.Models.Enums.RepLayoutCmdType)").Append(prop.RepLayoutType).AppendLine(",");
                    sb.Append("                        minimalParseMode: ").Append(prop.MinimalParseMode is int pm ? $"(global::Unreal.Core.Models.Enums.ParseMode){pm}" : "null").AppendLine(",");
                    sb.Append("                        hasRepMovement: ").Append(prop.HasRepMovement ? "true" : "false").AppendLine(",");
                    sb.Append("                        locationQuantizationLevel: (global::Unreal.Core.Models.Enums.VectorQuantization)").Append(prop.LocationQuantizationLevel).AppendLine(",");
                    sb.Append("                        rotationQuantizationLevel: (global::Unreal.Core.Models.Enums.RotatorQuantization)").Append(prop.RotationQuantizationLevel).AppendLine(",");
                    sb.Append("                        velocityQuantizationLevel: (global::Unreal.Core.Models.Enums.VectorQuantization)").Append(prop.VelocityQuantizationLevel).AppendLine(",");
                    sb.Append("                        arrayElementType: ").Append(prop.ArrayElementTypeName is not null ? $"typeof({prop.ArrayElementTypeName})" : "null").AppendLine(",");

                    sb.Append("                        defaultValue: ");
                    switch (prop.DefaultKind)
                    {
                        case DefaultValueKind.EnumMaxInt:
                            sb.Append(prop.EnumMaxDefault.ToString(CultureInfo.InvariantCulture));
                            break;
                        case DefaultValueKind.DefaultStruct:
                            sb.Append("default(").Append(prop.PropertyTypeName).Append(')');
                            break;
                        default:
                            sb.Append("null");
                            break;
                    }
                    sb.AppendLine(",");

                    sb.Append("                        setter: ");
                    if (prop.CanSetDirectly)
                    {
                        if (prop.NullableEnumUnderlyingName is not null)
                        {
                            sb.Append("static (target, value) => ((")
                              .Append(type.TypeName)
                              .Append(")target).")
                              .Append(prop.PropertyName)
                              .Append(" = value is null ? null : (")
                              .Append(prop.NullableEnumUnderlyingName)
                              .Append(")value");
                        }
                        else
                        {
                            sb.Append("static (target, value) => ((")
                              .Append(type.TypeName)
                              .Append(")target).")
                              .Append(prop.PropertyName)
                              .Append(" = (")
                              .Append(prop.PropertyTypeNullableName)
                              .Append(")value!");
                        }
                    }
                    else
                    {
                        sb.Append("null");
                    }
                    sb.AppendLine(",");

                    sb.Append("                        readAndSet: ");
                    if (prop.ReadExpression is not null)
                    {
                        sb.Append("static (target, reader) => { var value = ")
                          .Append(prop.ReadExpression)
                          .Append("; if (")
                          .Append(prop.ReadIsReference ? "value is null || " : string.Empty)
                          .Append("reader.IsError) return false; ((")
                          .Append(type.TypeName)
                          .Append(")target).")
                          .Append(prop.PropertyName)
                          .Append(" = value; return true; }");
                    }
                    else
                    {
                        sb.Append("null");
                    }
                    sb.AppendLine(",");

                    sb.Append("                        resetAction: ");
                    if (prop.CanSetDirectly)
                    {
                        switch (prop.DefaultKind)
                        {
                            case DefaultValueKind.EnumMaxInt:
                                sb.Append("static target => ((")
                                  .Append(type.TypeName)
                                  .Append(")target).")
                                  .Append(prop.PropertyName)
                                  .Append(" = (")
                                  .Append(prop.PropertyTypeNullableName)
                                  .Append(")")
                                  .Append(prop.EnumMaxDefault.ToString(CultureInfo.InvariantCulture));
                                break;
                            case DefaultValueKind.DefaultStruct:
                                sb.Append("static target => ((")
                                  .Append(type.TypeName)
                                  .Append(")target).")
                                  .Append(prop.PropertyName)
                                  .Append(" = default");
                                break;
                            default:
                                sb.Append("static target => ((")
                                  .Append(type.TypeName)
                                  .Append(")target).")
                                  .Append(prop.PropertyName)
                                  .Append(" = null");
                                break;
                        }
                    }
                    else
                    {
                        sb.Append("null");
                    }
                    sb.AppendLine("),");
                }
                sb.AppendLine("                ],");
            }

            if (type.RpcProperties.Count == 0)
            {
                sb.AppendLine("                classNetCacheProperties: []),");
            }
            else
            {
                sb.AppendLine("                classNetCacheProperties:");
                sb.AppendLine("                [");
                foreach (var rpc in type.RpcProperties)
                {
                    sb.AppendLine("                    new global::Unreal.Core.GeneratedClassNetCachePropertyMetadata(");
                    sb.Append("                        propertyName: ").Append(FormatString(rpc.PropertyName)).AppendLine(",");
                    sb.Append("                        propertyType: typeof(").Append(rpc.PropertyTypeName).AppendLine("),");
                    sb.Append("                        name: ").Append(FormatString(rpc.Name)).AppendLine(",");
                    sb.Append("                        pathName: ").Append(FormatString(rpc.PathName)).AppendLine(",");
                    sb.Append("                        enablePropertyChecksum: ").Append(rpc.EnablePropertyChecksum ? "true" : "false").AppendLine(",");
                    sb.Append("                        isFunction: ").Append(rpc.IsFunction ? "true" : "false").AppendLine(",");
                    sb.Append("                        isCustomStruct: ").Append(rpc.IsCustomStruct ? "true" : "false").AppendLine("),");
                }
                sb.AppendLine("                ]),");
            }
            }

            sb.AppendLine("        ]);");
            sb.AppendLine("    }");
        }
        sb.AppendLine("}");

        return sb.ToString();
    }

    private static string SanitizeIdentifier(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }
        return sb.Length == 0 ? "Assembly" : sb.ToString();
    }

    private static string FormatStringOrNull(string? value) =>
        value is null ? "null" : FormatString(value);

    private static string FormatString(string value) =>
        SymbolDisplay.FormatLiteral(value, quote: true);

    private enum DefaultValueKind
    {
        Null,
        DefaultStruct,
        EnumMaxInt,
    }

    private sealed record TypeModel(
        string TypeName,
        bool CanEmitExportFactory,
        bool CanEmitPropertyFactory,
        string? GroupPath,
        int GroupMinimalParseMode,
        string? GroupPrefix,
        int GroupPrefixMinimalParseMode,
        string? SubGroupPath,
        int SubGroupMinimalParseMode,
        string? ClassNetCachePath,
        int ClassNetCacheMinimalParseMode,
        string? PlayerControllerPath,
        EquatableArray<PropertyModel> Properties,
        EquatableArray<RpcPropertyModel> RpcProperties);

    private sealed record PropertyModel(
        string PropertyName,
        string PropertyTypeName,
        string PropertyTypeNullableName,
        bool IsHandle,
        string? ExportName,
        uint Handle,
        int RepLayoutType,
        int? MinimalParseMode,
        bool HasRepMovement,
        int LocationQuantizationLevel,
        int RotationQuantizationLevel,
        int VelocityQuantizationLevel,
        string? ArrayElementTypeName,
        DefaultValueKind DefaultKind,
        int EnumMaxDefault,
        bool CanSetDirectly,
        string? NullableEnumUnderlyingName,
        string? ReadExpression,
        bool ReadIsReference);

    private sealed record RpcPropertyModel(
        string PropertyName,
        string PropertyTypeName,
        string Name,
        string PathName,
        bool EnablePropertyChecksum,
        bool IsFunction,
        bool IsCustomStruct);

    private readonly struct EquatableArray<T>(T[] items) : IEquatable<EquatableArray<T>>
        where T : IEquatable<T>
    {
        private readonly T[] _items = items;

        public int Count => _items?.Length ?? 0;

        public T this[int index] => (_items ?? Array.Empty<T>())[index];

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)(_items ?? Array.Empty<T>())).GetEnumerator();

        public bool Equals(EquatableArray<T> other)
        {
            var a = _items ?? Array.Empty<T>();
            var b = other._items ?? Array.Empty<T>();
            if (a.Length != b.Length)
            {
                return false;
            }

            for (var i = 0; i < a.Length; i++)
            {
                if (!EqualityComparer<T>.Default.Equals(a[i], b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var items = _items ?? Array.Empty<T>();
            unchecked
            {
                var hash = 17;
                foreach (var item in items)
                {
                    hash = (hash * 31) + EqualityComparer<T>.Default.GetHashCode(item);
                }
                return hash;
            }
        }
    }
}
