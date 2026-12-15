using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace MiniValidation;

internal class TypeDetailsCache
{
    private static readonly MemberDetails[] _emptyMemberDetails = Array.Empty<MemberDetails>();
    private static long _refreshVersion;

    private readonly MiniValidationOptions? _options;
    private readonly ConcurrentDictionary<Type, bool> _suppressedChildren = new();
    private CacheState _state = new(0);

    static TypeDetailsCache() =>
        TypeDescriptor.Refreshed += _ => Interlocked.Increment(ref _refreshVersion);

    internal static TypeDetailsCache Default { get; } = new();

    public TypeDetailsCache(MiniValidationOptions? options = null) => _options = options;

    public bool HasCustomRules => _options is not null;

    public bool SuppressesChildValidation(Type type) =>
        _suppressedChildren.GetOrAdd(type, static (type, options) =>
            IsNonValidatableType(type)
            || typeof(Uri).IsAssignableFrom(type)
            || type == typeof(CancellationToken)
            || typeof(Stream).IsAssignableFrom(type)
            || IsFormType(type)
            || options?.SuppressesChildValidation(type) == true, _options);

    private static bool IsFormType(Type type)
    {
        if (IsFormContract(type))
        {
            return true;
        }

        foreach (var contract in type.GetInterfaces())
        {
            if (IsFormContract(contract))
            {
                return true;
            }
        }

        return false;

        static bool IsFormContract(Type type) => type.IsInterface && type.FullName is
            "Microsoft.AspNetCore.Http.IFormFile"
            or "Microsoft.AspNetCore.Http.IFormCollection"
            or "Microsoft.AspNetCore.Http.IFormFileCollection";
    }

    public (MemberDetails[] Members, bool RequiresAsync) Get(Type type)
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

            // Replace the whole state because a refresh can change metadata derived from a child type.
            var replacement = new CacheState(version);
            if (Interlocked.CompareExchange(ref _state, replacement, state) == state)
            {
                state = replacement;
                break;
            }
        }

        if (!state.Details.TryGetValue(type, out var details))
        {
            Visit(type, new HashSet<Type>(), state);
            details = state.Details[type];
        }

        return details;
    }

    // Returns whether validating an object of the specified type (or its descendants) requires async validation.
    private bool Visit(Type type, HashSet<Type> visited, CacheState state)
    {
        if (state.Details.TryGetValue(type, out var cached))
        {
            return cached.RequiresAsync;
        }

        if (!visited.Add(type))
        {
            return false;
        }

        if (DoNotRecurseIntoMembersOf(type) || IsNonValidatableType(type))
        {
            state.Details[type] = (_emptyMemberDetails, false);
            return false;
        }

        var requiresAsync = typeof(IAsyncValidatableObject).IsAssignableFrom(type);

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
        var hasMembersOfOwnType = false;
        var hasValidatableMembers = false;

        foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.FlattenHierarchy))
        {
            if (property.GetMethod is null || property.GetIndexParameters().Length > 0)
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

        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.FlattenHierarchy))
        {
            if (field.FieldType.IsPointer || field.FieldType.IsFunctionPointer || field.FieldType.IsByRefLike || field.FieldType.IsByRef)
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
                var keepMember = member.Type != type || (hasValidatableMembers || HasCachedMembers(member.EnumerableType));
                if (!keepMember)
                {
                    membersToValidate.RemoveAt(i);
                }
            }
        }

        state.Details[type] = (membersToValidate?.ToArray() ?? _emptyMemberDetails, requiresAsync);
        return requiresAsync;

        bool HasCachedMembers(Type? type) =>
            type is not null && state.Details.TryGetValue(type, out var details) && details.Members.Length > 0;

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
                childRequiresAsync |= Visit(enumerableType, visited, state);
            }

            // Defer fully checking members that are of the same type we're currently building the cache for.
            // Keep them if the type has any validation to perform.
            if (type == memberType)
            {
                requiresAsync |= childRequiresAsync;
                AddMember(recurse: true, enumerableType);
                hasMembersOfOwnType = true;
                return;
            }

            childRequiresAsync |= Visit(memberType, visited, state);
            requiresAsync |= childRequiresAsync;
            var memberTypeHasMembers = HasCachedMembers(memberType);
            // Arrays are sealed and otherwise skipped when their elements only validate themselves.
            var validateEnumerableDirectly = enumerableType is not null
                && (HasCachedMembers(enumerableType) || (memberType.IsArray && IsValidatableObject(enumerableType)));
            var recurse = validateEnumerableDirectly || memberTypeHasMembers
                || IsValidatableObject(memberType)
                || !memberType.IsSealed;

            if (recurse || hasValidationOnMember)
            {
                hasValidatableMembers = true;
                AddMember(recurse, validateEnumerableDirectly ? enumerableType : null);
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

    private sealed class CacheState
    {
        public CacheState(long version) => Version = version;

        public long Version { get; }
        public ConcurrentDictionary<Type, (MemberDetails[] Members, bool RequiresAsync)> Details { get; } = new();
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
            customAttributes = customAttributes
                .Concat(typeDescriptorAttributes
                    .Cast<Attribute>()
                    .Where(attr => !IsDuplicateTypeDescriptorAttribute(attr, propertyAttributes)));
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

internal record MemberDetails(string Name, DisplayAttribute? DisplayAttribute, Type Type, Func<object, object?> MemberGetter, ValidationAttribute[] ValidationAttributes, bool Recurse, bool SkipRecursion, Type? EnumerableType, bool ChildRequiresAsync)
{
    public object? GetValue(object target) => MemberGetter(target);

    public bool IsEnumerable => EnumerableType != null;

    public bool HasValidationAttributes => ValidationAttributes.Length > 0;

    public bool HasAsyncValidationAttributes { get; } = TypeDetailsCache.HasAsyncValidationAttributes(ValidationAttributes);
}
