using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MiniValidation;

/// <summary>
/// Configures recursive validation and validation error keys.
/// </summary>
public sealed class MiniValidationOptions
{
    private readonly IReadOnlyList<Type> _suppressedChildTypes = Array.Empty<Type>();
    private readonly JsonSerializerOptions? _jsonSerializerOptions;
    private readonly bool _enablePolymorphicTraversal = true;

    /// <summary>
    /// Gets or initializes whether nested branches are traversed solely because a runtime subtype
    /// might require validation. Defaults to <see langword="true"/>. When disabled, declared types
    /// determine whether to traverse a branch, but objects reached are still validated by runtime type.
    /// </summary>
    public bool EnablePolymorphicTraversal
    {
        get => _enablePolymorphicTraversal;
        init
        {
            _enablePolymorphicTraversal = value;
            Cache = CreateCache();
        }
    }

    /// <summary>
    /// Gets or initializes the serializer options used to name members in validation error keys.
    /// When supplied, <see cref="System.Text.Json.Serialization.JsonPropertyNameAttribute"/> takes precedence over
    /// <see cref="System.Text.Json.JsonSerializerOptions.PropertyNamingPolicy"/>, which is captured at initialization.
    /// The default is <see langword="null"/>, which preserves CLR member names.
    /// </summary>
    public JsonSerializerOptions? JsonSerializerOptions
    {
        get => _jsonSerializerOptions;
        init
        {
            _jsonSerializerOptions = value;
            JsonPropertyNamingPolicy = value?.PropertyNamingPolicy;
            Cache = CreateCache();
        }
    }

    /// <summary>
    /// Gets or initializes the types to skip when reached as children, including derived types and interface implementations.
    /// These types are in addition to MiniValidation's built-in child suppression rules.
    /// Member validation attributes on the parent still run. These rules do not suppress a root value.
    /// </summary>
    /// <exception cref="ArgumentNullException">The list of types is null.</exception>
    /// <exception cref="ArgumentException">A supplied type is null or contains unbound generic parameters.</exception>
    public IReadOnlyList<Type> SuppressChildValidationTypes
    {
        get => _suppressedChildTypes;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var types = value.ToArray();
            foreach (var type in types)
            {
                if (type is null || type.ContainsGenericParameters)
                {
                    throw new ArgumentException("Suppression types must be non-null and cannot contain unbound generic parameters.", nameof(value));
                }
            }

            _suppressedChildTypes = Array.AsReadOnly(types);
            Cache = CreateCache();
        }
    }

    internal TypeDetailsCache Cache { get; private init; } = TypeDetailsCache.Default;
    internal JsonNamingPolicy? JsonPropertyNamingPolicy { get; private init; }

    private TypeDetailsCache CreateCache() =>
        _enablePolymorphicTraversal && _suppressedChildTypes.Count == 0 && _jsonSerializerOptions is null
            ? TypeDetailsCache.Default : new(this);

    internal bool SuppressesChildValidation(Type type)
    {
        for (var i = 0; i < _suppressedChildTypes.Count; i++)
        {
            if (_suppressedChildTypes[i].IsAssignableFrom(type))
            {
                return true;
            }
        }

        return false;
    }
}
