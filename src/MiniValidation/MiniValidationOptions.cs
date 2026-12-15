using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniValidation;

/// <summary>
/// Configures which nested values are skipped during recursive validation.
/// </summary>
public sealed class MiniValidationOptions
{
    private readonly IReadOnlyList<Type> _suppressedChildTypes = Array.Empty<Type>();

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
            Cache = types.Length == 0 ? TypeDetailsCache.Default : new TypeDetailsCache(this);
        }
    }

    internal TypeDetailsCache Cache { get; private init; } = TypeDetailsCache.Default;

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
