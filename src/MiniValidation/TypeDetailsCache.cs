using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace MiniValidation;

internal class TypeDetailsCache
{
    private const BindingFlags PublicInstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.FlattenHierarchy;
    private static readonly MemberDetails[] _emptyMemberDetails = Array.Empty<MemberDetails>();
    private static readonly TypeDetails _emptyDetails = new(_emptyMemberDetails, Array.Empty<ValidationAttribute>(), false, false, _emptyMemberDetails);
    private static long _refreshVersion;
    private readonly MiniValidationOptions? _options;
    private readonly ConcurrentDictionary<Type, bool> _suppressedChildren = new();
    private readonly ConcurrentDictionary<Type, Type?> _declaredElementTypes = new();
    private readonly ConcurrentDictionary<Type, Dictionary<string, string>>? _jsonErrorNames;
    private CacheState _state = new(0);

    static TypeDetailsCache() =>
        TypeDescriptor.Refreshed += _ => Interlocked.Increment(ref _refreshVersion);

    internal static TypeDetailsCache Default { get; } = new();

    public TypeDetailsCache(MiniValidationOptions? options = null)
    {
        _options = options;
        if (options?.JsonSerializerOptions is not null)
        {
            _jsonErrorNames = new();
        }
    }

    public bool HasCustomChildSuppression => _options?.SuppressChildValidationTypes.Count > 0;

    public bool EnablePolymorphicTraversal => _options?.EnablePolymorphicTraversal ?? true;

    public Dictionary<string, string>? GetErrorNames(Type type) =>
        _jsonErrorNames?.GetOrAdd(type, static (type, policy) => GetJsonErrorNames(type, policy), _options?.JsonPropertyNamingPolicy);

    private static Dictionary<string, string> GetJsonErrorNames(Type type, JsonNamingPolicy? policy)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(PublicInstanceMembers))
        {
            if (IsSupportedProperty(property))
            {
                AddName(property);
            }
        }

        foreach (var field in type.GetFields(PublicInstanceMembers))
        {
            if (IsSupportedMemberType(field.FieldType))
            {
                AddName(field);
            }
        }

        return names;

        void AddName(MemberInfo member)
        {
            var name = member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                ?? (policy is null ? member.Name : policy.ConvertName(member.Name)
                    ?? throw new InvalidOperationException($"The JSON naming policy returned null for member '{member.Name}'."));
            names.TryAdd(member.Name, name);
        }
    }

    public bool SuppressesChildValidation(Type type) =>
        _suppressedChildren.GetOrAdd(type, static (type, options) =>
            IsNonValidatableType(type)
            || typeof(Uri).IsAssignableFrom(type)
            || type == typeof(CancellationToken)
            || typeof(Stream).IsAssignableFrom(type)
            || IsFormContract(type)
            || Array.Exists(type.GetInterfaces(), IsFormContract)
            || options?.SuppressesChildValidation(type) == true, _options);

    private static bool IsFormContract(Type type) => type.IsInterface && type.FullName is
        "Microsoft.AspNetCore.Http.IFormFile"
        or "Microsoft.AspNetCore.Http.IFormCollection"
        or "Microsoft.AspNetCore.Http.IFormFileCollection";

    public TypeDetails Get(Type type)
    {
        var state = GetState();
        return Get(type, state);
    }

    public TypeRootDetails GetRoot(Type type)
    {
        var state = GetState();
        if (!state.Roots.TryGetValue(type, out var root))
        {
            root = state.Roots.GetOrAdd(type, new TypeRootDetails(type, Get(type, state)));
        }

        return root;
    }

    private CacheState GetState()
    {
        CacheState state;
        while (true)
        {
            state = Volatile.Read(ref _state);
            var version = Volatile.Read(ref _refreshVersion);
            if (state.Version == version)
            {
                break;
            }

            var replacement = new CacheState(version);
            if (Interlocked.CompareExchange(ref _state, replacement, state) == state)
            {
                state = replacement;
                break;
            }
        }

        return state;
    }

    private TypeDetails Get(Type type, CacheState state)
    {
        if (!state.Details.TryGetValue(type, out var details))
        {
            Visit(type, new Dictionary<Type, (bool HasAttributes, bool HasAsyncAttributes)>(), state.Details);
            details = state.Details[type];
        }

        return details;
    }

    public bool HasDeclaredValidation(Type type)
    {
        var state = GetState();
        return state.DeclaredValidation.GetOrAdd(type, static (candidate, context) =>
            context.Cache.HasDeclaredValidation(candidate, new HashSet<Type>(), context.State), (Cache: this, State: state));
    }

    public Type? GetDeclaredElementType(Type type) => _declaredElementTypes.GetOrAdd(type, GetExternalEnumerableType);

    // Search by reachability so a cycle with no validation does not keep a branch alive.
    private bool HasDeclaredValidation(Type type, HashSet<Type> visited, CacheState state)
    {
        if (SuppressesChildValidation(type) || !visited.Add(type))
        {
            return false;
        }

        var details = Get(type, state);
        if (IsValidatableObject(type) || details.HasValidationAttributes || details.HasMemberValidationAttributes
            || (GetDeclaredElementType(type) is { } elementType && HasDeclaredValidation(elementType, visited, state)))
        {
            return true;
        }

        foreach (var member in details.Members)
        {
            if (!member.SkipRecursion && HasDeclaredValidation(member.Type, visited, state))
            {
                return true;
            }
        }

        foreach (var member in details.ExternalCandidates)
        {
            if (HasDeclaredValidation(member.Type, visited, state))
            {
                return true;
            }
        }

        return false;
    }

    // Returns whether validating an object of the specified type (or its descendants) requires async validation.
    private bool Visit(Type type, Dictionary<Type, (bool HasAttributes, bool HasAsyncAttributes)> visited, ConcurrentDictionary<Type, TypeDetails> cache)
    {
        if (cache.TryGetValue(type, out var cached))
        {
            return cached.RequiresAsync;
        }

        if (visited.TryGetValue(type, out var visiting))
        {
            return visiting.HasAsyncAttributes;
        }

        if (IsNonValidatableType(type))
        {
            cache[type] = _emptyDetails;
            return false;
        }

        var typeAttributes = TypeDescriptor.GetAttributes(type).OfType<ValidationAttribute>().ToArray();
        var hasAsyncTypeAttributes = HasAsyncValidationAttributes(typeAttributes);
        if (DoNotRecurseIntoMembersOf(type))
        {
            cache[type] = typeAttributes.Length == 0 ? _emptyDetails : new(_emptyMemberDetails, typeAttributes, hasAsyncTypeAttributes, hasAsyncTypeAttributes, _emptyMemberDetails);
            return hasAsyncTypeAttributes;
        }

        visited.Add(type, (typeAttributes.Length > 0, hasAsyncTypeAttributes));
        var requiresAsync = hasAsyncTypeAttributes || typeof(IAsyncValidatableObject).IsAssignableFrom(type);

        // Find a constructor that matches the Deconstruct method (this will be the primary constuctor for record types)
        ParameterInfo[]? primaryCtorParams = null;
        foreach (var ctor in type.GetConstructors())
        {
            if (ctor.DeclaringType != type) continue;

            // Parameters to Deconstruct are 'byref' so need to call MakeByRefType()
            var deconstructParams = ctor.GetParameters().Select(p => p.ParameterType.IsByRef ? p.ParameterType : p.ParameterType.MakeByRefType()).ToArray();
            if (type.GetMethod("Deconstruct", deconstructParams) is { } deconstruct && deconstruct.DeclaringType == type)
            {
                primaryCtorParams = ctor.GetParameters();
            }
        }

        List<MemberDetails>? membersToValidate = null;
        List<MemberDetails>? externalCandidates = null;
        var hasMembersOfOwnType = false;
        var hasValidatableMembers = false;

        var properties = type.GetProperties(PublicInstanceMembers).AsEnumerable();
        if (!EnablePolymorphicTraversal && type.IsInterface)
        {
            properties = properties.Concat(type.GetInterfaces().SelectMany(static i => i.GetProperties(PublicInstanceMembers)));
        }

        foreach (var property in properties)
        {
            if (!IsSupportedProperty(property))
            {
                continue;
            }

            var (validationAttributes, displayAttribute, skipRecursionAttribute) = TypeDetailsCache.GetPropertyAttributes(primaryCtorParams, property);
            VisitMember(
                property,
                property.PropertyType,
                validationAttributes,
                displayAttribute,
                skipRecursionAttribute is not null);
        }

        foreach (var field in type.GetFields(PublicInstanceMembers))
        {
            if (!IsSupportedMemberType(field.FieldType))
            {
                continue;
            }

            var (validationAttributes, displayAttribute, skipRecursionAttribute) = TypeDetailsCache.GetFieldAttributes(field);
            VisitMember(
                field,
                field.FieldType,
                validationAttributes,
                displayAttribute,
                skipRecursionAttribute is not null);
        }

        if (hasMembersOfOwnType && membersToValidate != null)
        {
            // Remove members of same type if there's nothing to validate on them
            for (var i = membersToValidate.Count - 1; i >= 0; i--)
            {
                var member = membersToValidate[i];
                var keepMember = member.Type != type || (typeAttributes.Length > 0 || hasValidatableMembers || HasCachedValidation(member.EnumerableType));
                if (!keepMember)
                {
                    if (!member.SkipRecursion)
                    {
                        (externalCandidates ??= new()).Add(member);
                    }
                    membersToValidate.RemoveAt(i);
                }
            }
        }

        cache[type] = new(membersToValidate?.ToArray() ?? _emptyMemberDetails, typeAttributes, hasAsyncTypeAttributes, requiresAsync,
            externalCandidates?.ToArray() ?? _emptyMemberDetails);
        return requiresAsync;

        bool HasCachedValidation(Type? candidateType) =>
            candidateType is not null
            && (cache.TryGetValue(candidateType, out var details)
                ? details.Members.Length > 0 || details.HasValidationAttributes
                : visited.TryGetValue(candidateType, out var candidate) && candidate.HasAttributes);

        void VisitMember(
            MemberInfo member,
            Type memberType,
            ValidationAttribute[]? validationAttributes,
            DisplayAttribute? displayAttribute,
            bool skipRecursion)
        {
            validationAttributes ??= Array.Empty<ValidationAttribute>();
            var hasValidationOnMember = validationAttributes.Length > 0;
            var childRequiresAsync = false;
            requiresAsync |= HasAsyncValidationAttributes(validationAttributes);

            skipRecursion |= SuppressesChildValidation(memberType);
            if (skipRecursion)
            {
                if (hasValidationOnMember)
                {
                    AddMember(recurse: false, enumerableType: null);
                }

                return;
            }

            var enumerableType = GetEnumerableType(memberType);
            if (enumerableType is not null && SuppressesChildValidation(enumerableType))
            {
                enumerableType = null;
            }

            if (enumerableType != null)
            {
                childRequiresAsync |= Visit(enumerableType, visited, cache);
                requiresAsync |= childRequiresAsync;
            }

            // Defer fully checking members that are of the same type we're currently building the cache for.
            // Keep them if the type has any validation to perform.
            if (type == memberType)
            {
                AddMember(recurse: true, enumerableType);
                hasMembersOfOwnType = true;
                return;
            }

            childRequiresAsync |= Visit(memberType, visited, cache);
            requiresAsync |= childRequiresAsync;
            var memberTypeHasValidation = HasCachedValidation(memberType);
            // Keep otherwise-pruned sealed containers when a runtime element type can add validation.
            var validateEnumerableDirectly = enumerableType is not null
                && (HasCachedValidation(enumerableType)
                    || (memberType.IsArray && IsValidatableObject(enumerableType))
                    || (memberType.IsSealed && !memberTypeHasValidation && !IsValidatableObject(memberType)
                        && EnablePolymorphicTraversal && !enumerableType.IsSealed));
            var recurse = validateEnumerableDirectly || memberTypeHasValidation
                || IsValidatableObject(memberType)
                || (EnablePolymorphicTraversal && !memberType.IsSealed);

            if (recurse || hasValidationOnMember)
            {
                hasValidatableMembers = true;
                AddMember(recurse, validateEnumerableDirectly ? enumerableType : null);
            }
            else
            {
                // Retain pruned members for provider-based discovery without compiling unused getters.
                Func<object, object?> getter = member is PropertyInfo property
                    ? target => property.GetValue(target, BindingFlags.DoNotWrapExceptions, binder: null, index: null, culture: null)
                    : ((FieldInfo)member).GetValue;
                var externalEnumerableType = memberType.IsArray ? GetExternalEnumerableType(memberType) : enumerableType;
                (externalCandidates ??= new()).Add(new(member.Name, null, memberType, getter, validationAttributes, false, false, externalEnumerableType, childRequiresAsync));
            }

            void AddMember(bool recurse, Type? enumerableType)
            {
                var getter = member is PropertyInfo property
                    ? PropertyHelper.MakeNullSafeFastPropertyGetter(property)
                    : PropertyHelper.MakeNullSafeFastFieldGetter((FieldInfo)member);
                membersToValidate ??= new List<MemberDetails>();
                membersToValidate.Add(new(member.Name, displayAttribute, memberType, getter, validationAttributes, recurse, skipRecursion, enumerableType, childRequiresAsync));
                hasValidatableMembers |= hasValidationOnMember;
            }
        }
    }

    private static bool IsSupportedProperty(PropertyInfo property) =>
        property.GetMethod is not null && property.GetIndexParameters().Length == 0 && IsSupportedMemberType(property.PropertyType);

    private sealed class CacheState
    {
        public CacheState(long version) => Version = version;

        public long Version { get; }
        public ConcurrentDictionary<Type, TypeDetails> Details { get; } = new();
        public ConcurrentDictionary<Type, bool> DeclaredValidation { get; } = new();
        public ConcurrentDictionary<Type, TypeRootDetails> Roots { get; } = new();
    }

    private static bool IsValidatableObject(Type type) =>
        typeof(IValidatableObject).IsAssignableFrom(type) || typeof(IAsyncValidatableObject).IsAssignableFrom(type);

    internal static bool HasAsyncValidationAttributes(ValidationAttribute[] validationAttributes)
    {
#if NET11_0_OR_GREATER
        foreach (var attribute in validationAttributes)
        {
            if (attribute is AsyncValidationAttribute)
            {
                return true;
            }
        }
#endif
        return false;
    }

    private static bool DoNotRecurseIntoMembersOf(Type type) =>
        type == typeof(object)
        || type.IsPrimitive
        || type.IsArray
        || type.IsPointer
        || type.IsEnum
        || type == typeof(string)
        || type == typeof(decimal)
        || type == typeof(DateTime)
        || type == typeof(DateTimeOffset)
        || type == typeof(DateOnly)
        || type == typeof(TimeOnly)
        ;

    private static bool IsSupportedMemberType(Type type) =>
        !type.IsPointer && !type.IsFunctionPointer && !type.IsByRefLike && !type.IsByRef;

    internal static bool IsNonValidatableType(Type type) =>
        typeof(Delegate).IsAssignableFrom(type)
        || typeof(MemberInfo).IsAssignableFrom(type)
        || typeof(ParameterInfo).IsAssignableFrom(type)
        || typeof(Module).IsAssignableFrom(type)
        || typeof(Assembly).IsAssignableFrom(type)
        || IsKnownNonValidatableFrameworkType(type);

    private static bool IsKnownNonValidatableFrameworkType(Type type)
    {
        var @namespace = type.Namespace;
        return @namespace is not null
            && (@namespace == "System.Text.Json"
                || @namespace.StartsWith("System.Text.Json.", StringComparison.Ordinal)
                || @namespace == "Newtonsoft.Json.Linq"
                || @namespace.StartsWith("Newtonsoft.Json.Linq.", StringComparison.Ordinal)
                || @namespace == "Microsoft.AspNetCore.JsonPatch"
                || @namespace.StartsWith("Microsoft.AspNetCore.JsonPatch.", StringComparison.Ordinal)
                || @namespace == "Microsoft.AspNetCore.OData.Deltas"
                || @namespace.StartsWith("Microsoft.AspNetCore.OData.Deltas.", StringComparison.Ordinal));
    }

    private static (ValidationAttribute[]?, DisplayAttribute?, SkipRecursionAttribute?) GetPropertyAttributes(ParameterInfo[]? primaryCtorParameters, PropertyInfo property)
    {
        IEnumerable<Attribute>? paramAttributes = null;
        if (primaryCtorParameters is { } ctorParams)
        {
            foreach (var parameter in ctorParams)
            {
                if (string.Equals(parameter.Name, property.Name, StringComparison.Ordinal)
                    && parameter.ParameterType == property.PropertyType)
                {
                    // Matching parameter found
                    paramAttributes = parameter.GetCustomAttributes();
                    break;
                }
            }
        }

        var propertyAttributes = property.GetCustomAttributes().ToArray();
        var customAttributes = paramAttributes is not null
            ? paramAttributes.Concat(propertyAttributes)
            : propertyAttributes.AsEnumerable();

        if (TryGetAttributesViaTypeDescriptor(property, out var typeDescriptorAttributes))
        {
            var propertyTypeAttributes = TypeDescriptor.GetAttributes(property.PropertyType).OfType<ValidationAttribute>();
            customAttributes = customAttributes
                .Concat(typeDescriptorAttributes
                    .Cast<Attribute>()
                    // Property descriptors include attributes copied from the property type.
                    .Where(attr => (attr is not ValidationAttribute || !propertyTypeAttributes.Any(typeAttr => ReferenceEquals(typeAttr, attr)))
                        && !IsDuplicateTypeDescriptorAttribute(attr, propertyAttributes)));
        }

        return GetValidationMetadata(property, property.PropertyType, customAttributes);
    }

    private static (ValidationAttribute[]?, DisplayAttribute?, SkipRecursionAttribute?) GetFieldAttributes(FieldInfo field)
    {
        return GetValidationMetadata(field, field.FieldType, field.GetCustomAttributes());
    }

    private static (ValidationAttribute[]?, DisplayAttribute?, SkipRecursionAttribute?) GetValidationMetadata(
        MemberInfo member, Type memberType, IEnumerable<Attribute> customAttributes)
    {
        List<ValidationAttribute>? validationAttributes = null;
        DisplayAttribute? displayAttribute = null;
        SkipRecursionAttribute? skipRecursionAttribute = null;
        var hasRequiredMemberAttribute = false;

        foreach (var attr in customAttributes)
        {
            if (attr is ValidationAttribute validationAttr)
            {
                validationAttributes ??= new();
                validationAttributes.Add(validationAttr);
            }
            else if (attr is DisplayAttribute displayAttr)
            {
                displayAttribute = displayAttr;
            }
            else if (attr is SkipRecursionAttribute skipRecursionAttr)
            {
                skipRecursionAttribute = skipRecursionAttr;
            }
            else if (string.Equals(attr.GetType().FullName, "System.Runtime.CompilerServices.RequiredMemberAttribute", StringComparison.Ordinal))
            {
                hasRequiredMemberAttribute = true;
            }
        }

        if (hasRequiredMemberAttribute && !memberType.IsValueType && !IsReferenceTypeNullable(member))
        {
            validationAttributes ??= new();
            if (!validationAttributes.OfType<RequiredAttribute>().Any())
            {
                validationAttributes.Add(new RequiredAttribute());
            }
        }

        return new(validationAttributes?.ToArray(), displayAttribute, skipRecursionAttribute);
    }

    private static bool IsReferenceTypeNullable(MemberInfo member)
    {
        // Create context per lookup for thread safety during concurrent cache initialization
        var nullabilityContext = new NullabilityInfoContext();
        var nullabilityInfo = member is PropertyInfo property
            ? nullabilityContext.Create(property)
            : nullabilityContext.Create((FieldInfo)member);
        return nullabilityInfo.WriteState == NullabilityState.Nullable || nullabilityInfo.ReadState == NullabilityState.Nullable;
    }

    private static bool IsDuplicateTypeDescriptorAttribute(Attribute typeDescriptorAttribute, Attribute[] propertyAttributes)
    {
        foreach (var propertyAttribute in propertyAttributes)
        {
            if (AreEquivalentAttributes(propertyAttribute, typeDescriptorAttribute))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AreEquivalentAttributes(Attribute left, Attribute right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is not ValidationAttribute || right is not ValidationAttribute)
        {
            return false;
        }

        var attributeType = left.GetType();
        if (attributeType != right.GetType() || !Equals(left.TypeId, right.TypeId))
        {
            return false;
        }

        foreach (var property in attributeType.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (!TryGetPropertyValue(property, left, out var leftValue)
                || !TryGetPropertyValue(property, right, out var rightValue)
                || !AreAttributeValuesEqual(leftValue, rightValue))
            {
                return false;
            }
        }

        if (attributeType.Assembly != typeof(ValidationAttribute).Assembly)
        {
            // Only compare fields declared by custom attribute types. State on framework base types (e.g. ValidationAttribute) is exposed
            // via the public properties compared above, and their private fields can differ per instance (e.g. error message accessors).
            for (var currentType = attributeType; currentType is not null && currentType.Assembly != typeof(ValidationAttribute).Assembly; currentType = currentType.BaseType)
            {
                foreach (var field in currentType.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!AreAttributeValuesEqual(field.GetValue(left), field.GetValue(right)))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool TryGetPropertyValue(PropertyInfo property, Attribute attribute, out object? value)
    {
        try
        {
            value = property.GetValue(attribute);
            return true;
        }
        catch
        {
            value = null;
            return false;
        }
    }

    private static bool AreAttributeValuesEqual(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (left is Array leftArray && right is Array rightArray)
        {
            if (leftArray.Length != rightArray.Length)
            {
                return false;
            }

            for (var i = 0; i < leftArray.Length; i++)
            {
                if (!Equals(leftArray.GetValue(i), rightArray.GetValue(i)))
                {
                    return false;
                }
            }

            return true;
        }

        return Equals(left, right);
    }

    private static bool TryGetAttributesViaTypeDescriptor(PropertyInfo property, [NotNullWhen(true)] out IEnumerable<Attribute>? typeDescriptorAttributes)
    {
        var attributes = TypeDescriptor.GetProperties(property.ReflectedType!)
            .Cast<PropertyDescriptor>()
            .FirstOrDefault(x => x.Name == property.Name)
            ?.Attributes;

        if (attributes is { Count: > 0 } tdps)
        {
            typeDescriptorAttributes = tdps.Cast<Attribute>();
            return true;
        }

        typeDescriptorAttributes = null;
        return false;
    }

    internal static Type? GetExternalEnumerableType(Type type)
    {
        if (type.IsArray)
        {
            var elementType = type.GetElementType()!;
            return IsSupportedMemberType(elementType) ? elementType : null;
        }

        return GetEnumerableType(type);
    }

    private static Type? GetEnumerableType(Type type)
    {
        if (type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            return type.GetGenericArguments()[0];
        }

        foreach (var intType in type.GetInterfaces())
        {
            if (intType.IsGenericType && intType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                return intType.GetGenericArguments()[0];
            }
        }

        return null;
    }
}

// ExternalCandidates also retain declared edges for reachability checks when polymorphic traversal is disabled.
internal readonly record struct TypeDetails(MemberDetails[] Members, ValidationAttribute[] ValidationAttributes, bool HasAsyncValidationAttributes, bool RequiresAsync, MemberDetails[] ExternalCandidates)
{
    private readonly MemberFlags _memberFlags = GetMemberFlags(Members);

    public bool HasValidationAttributes => ValidationAttributes.Length > 0;

    public bool HasMemberValidationAttributes => (_memberFlags & MemberFlags.HasValidationAttributes) != 0;

    public bool HasMemberAsyncValidationAttributes => (_memberFlags & MemberFlags.HasAsyncValidationAttributes) != 0;

    public bool HasRecursiveMembers => (_memberFlags & MemberFlags.Recurse) != 0;

    private static MemberFlags GetMemberFlags(MemberDetails[] members)
    {
        var flags = MemberFlags.None;
        foreach (var member in members)
        {
            if (member.HasValidationAttributes)
            {
                flags |= MemberFlags.HasValidationAttributes;
            }

            if (member.HasAsyncValidationAttributes)
            {
                flags |= MemberFlags.HasAsyncValidationAttributes;
            }

            if (member.Recurse)
            {
                flags |= MemberFlags.Recurse;
            }
        }

        return flags;
    }

    [Flags]
    private enum MemberFlags : byte
    {
        None = 0,
        HasValidationAttributes = 1,
        HasAsyncValidationAttributes = 2,
        Recurse = 4,
    }
}

// Root-level answers memoized per cache state so TypeDescriptor refreshes discard them with the type details.
internal sealed class TypeRootDetails
{
    private const int Unknown = 0, False = 1, True = 2;
    private int _requiresValidation;
    private int _requiresShallowValidation;

    public TypeRootDetails(Type type, TypeDetails details)
    {
        Details = details;
        IsValidatableObject = typeof(IValidatableObject).IsAssignableFrom(type);
        IsAsyncValidatableObject = typeof(IAsyncValidatableObject).IsAssignableFrom(type);
        IsEnumerable = typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
    }

    public TypeDetails Details { get; }

    public bool IsValidatableObject { get; }

    public bool IsAsyncValidatableObject { get; }

    public bool IsEnumerable { get; }

    public bool TryGetRequiresValidation(bool recurse, out bool requiresValidation)
    {
        var value = Volatile.Read(ref recurse ? ref _requiresValidation : ref _requiresShallowValidation);
        requiresValidation = value == True;
        return value != Unknown;
    }

    public void SetRequiresValidation(bool recurse, bool requiresValidation) =>
        Volatile.Write(ref recurse ? ref _requiresValidation : ref _requiresShallowValidation, requiresValidation ? True : False);
}

internal record MemberDetails(string Name, DisplayAttribute? DisplayAttribute, Type Type, Func<object, object?> MemberGetter, ValidationAttribute[] ValidationAttributes, bool Recurse, bool SkipRecursion, Type? EnumerableType, bool ChildRequiresAsync = false)
{
    public object? GetValue(object target) => MemberGetter(target);

    public bool IsEnumerable => EnumerableType != null;

    public bool HasValidationAttributes => ValidationAttributes.Length > 0;

    public bool HasAsyncValidationAttributes { get; } = TypeDetailsCache.HasAsyncValidationAttributes(ValidationAttributes);
}
