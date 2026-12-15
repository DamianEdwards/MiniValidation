#if !NET11_0_OR_GREATER
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading;

namespace MiniValidation;

/// <summary>
/// Provides a way for an object to be validated asynchronously.
/// </summary>
/// <remarks>
/// This interface matches the shape of <c>System.ComponentModel.DataAnnotations.IAsyncValidatableObject</c> introduced in .NET 11.
/// When targeting .NET 11 or later, MiniValidation uses that interface instead and this type is not defined.
/// <see cref="MiniValidator"/> calls <see cref="ValidateAsync(ValidationContext, CancellationToken)"/> instead of
/// <see cref="IValidatableObject.Validate(ValidationContext)"/> for objects that implement this interface.
/// </remarks>
public interface IAsyncValidatableObject : IValidatableObject
{
    /// <summary>
    /// Determines whether the specified object is valid.
    /// </summary>
    /// <param name="validationContext">The validation context.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns>An asynchronous sequence that holds failed-validation information.</returns>
    IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, CancellationToken cancellationToken = default);
}
#endif