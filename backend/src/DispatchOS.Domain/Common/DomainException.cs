namespace DispatchOS.Domain.Common;

/// <summary>
/// Kinds of domain failure. The API maps each kind to an HTTP status code so that
/// clients receive predictable, machine-readable errors.
/// </summary>
public enum DomainErrorKind
{
    /// <summary>The request is well-formed but violates a business rule (422).</summary>
    RuleViolation,
    /// <summary>The operation conflicts with the current state of the resource (409).</summary>
    Conflict,
    /// <summary>The resource does not exist in the caller's organisation (404).</summary>
    NotFound,
}

/// <summary>A predictable business-rule failure with a stable error code.</summary>
public sealed class DomainException : Exception
{
    public DomainException(string code, string message, DomainErrorKind kind = DomainErrorKind.RuleViolation)
        : base(message)
    {
        Code = code;
        Kind = kind;
    }

    /// <summary>Stable, documented error code, e.g. <c>order.invalid_transition</c>.</summary>
    public string Code { get; }

    public DomainErrorKind Kind { get; }

    public static DomainException NotFound(string resource, Guid id) =>
        new($"{resource}.not_found", $"{resource} '{id}' was not found.", DomainErrorKind.NotFound);

    public static DomainException Conflict(string code, string message) =>
        new(code, message, DomainErrorKind.Conflict);
}
