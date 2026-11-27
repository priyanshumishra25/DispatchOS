namespace DispatchOS.Application.Common;

/// <summary>
/// Ambient, per-scope execution context: who is acting, for which organisation, and under which
/// correlation id. Populated from authenticated claims in the API, and set explicitly by
/// background workers for each unit of work. EF Core query filters read
/// <see cref="OrganisationId"/>; when it is null, organisation-scoped queries return nothing.
/// </summary>
public sealed class RequestContext
{
    public Guid? OrganisationId { get; private set; }
    public Guid? UserId { get; private set; }
    public string Actor { get; private set; } = "anonymous";
    public IReadOnlySet<string> Roles { get; private set; } = new HashSet<string>();
    public string CorrelationId { get; set; } = Guid.NewGuid().ToString("N");

    public Guid RequiredOrganisationId =>
        OrganisationId ?? throw new InvalidOperationException("No organisation is set for this operation.");

    public bool IsInRole(string role) => Roles.Contains(role);

    public void SetUser(Guid organisationId, Guid userId, string actor, IEnumerable<string> roles)
    {
        OrganisationId = organisationId;
        UserId = userId;
        Actor = actor;
        Roles = roles.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Used by background processes acting on behalf of the system within one organisation.</summary>
    public void SetSystem(Guid organisationId, string actor)
    {
        OrganisationId = organisationId;
        UserId = null;
        Actor = actor;
        Roles = new HashSet<string>(StringComparer.Ordinal);
    }

    public void Clear()
    {
        OrganisationId = null;
        UserId = null;
        Actor = "anonymous";
        Roles = new HashSet<string>();
    }
}
