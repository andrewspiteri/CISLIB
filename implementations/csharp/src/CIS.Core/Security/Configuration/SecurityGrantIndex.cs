using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace CIS.Security;

/// <summary>Locates candidate grants in one validated startup snapshot without storing callers or decisions.</summary>
/// <remarks>The immutable resource shapes are disjoint. A target-only grant has two nulls, an all-of-type
/// grant has a type and no identifier, and an exact grant has both. String equality on these record fields
/// is ordinal. The complete-grant evaluator must still examine every dimension of each candidate.</remarks>
internal sealed class SecurityGrantIndex
{
    internal const int MinimumIndexedGrants = 128;

    private readonly IReadOnlyList<CapabilityGrant> grants;
    private readonly FrozenDictionary<Resource, int>? heads;
    private readonly int[]? next;

    /// <summary>Builds one forward chain per resource shape using positions in the original catalog.</summary>
    /// <remarks>Small catalogs and policies without exact resources keep the linear scan. The index borrows
    /// immutable strings and stores one integer per grant, avoiding an array per enrolled identifier.</remarks>
    internal SecurityGrantIndex(IReadOnlyList<CapabilityGrant> grants)
    {
        this.grants = grants;
        if (grants.Count < MinimumIndexedGrants || !grants.Any(grant => grant.ResourceSelection == CapabilityResourceSelection.ExactResource))
        {
            return;
        }

        var first = new Dictionary<Resource, int>();
        next = new int[grants.Count];
        for (int position = grants.Count - 1; position >= 0; position--)
        {
            CapabilityGrant grant = grants[position];
            var resource = new Resource(grant.ResourceType, grant.ResourceIdentifier);
            next[position] = first.GetValueOrDefault(resource, grants.Count);
            first[resource] = position;
        }

        heads = first.ToFrozenDictionary();
    }

    /// <summary>Starts a fresh scan for the actual target of this authorization.</summary>
    /// <example>An exact country lookup considers both the selected country and all countries of that type.</example>
    internal Cursor Candidates(CapabilityTarget target)
    {
        int end = grants.Count;
        if (heads is null)
        {
            return new(this, 0, end);
        }

        int exact = heads.GetValueOrDefault(new Resource(target.ResourceType, target.ResourceIdentifier), end);
        int allOfType = target.ResourceType is null
            ? end
            : heads.GetValueOrDefault(new Resource(target.ResourceType, null), end);
        return new(this, exact, allOfType);
    }

    private readonly record struct Resource(string? Type, string? Identifier);

    /// <summary>Merges exact and all-of-type candidates in enrollment order without allocating per check.</summary>
    internal struct Cursor(SecurityGrantIndex index, int exact, int allOfType)
    {
        /// <summary>Returns the next original grant, including duplicates, or false at the catalog boundary.</summary>
        internal bool TryTake([NotNullWhen(true)] out CapabilityGrant? grant)
        {
            int position = Math.Min(exact, allOfType);
            if (position == index.grants.Count)
            {
                grant = null;
                return false;
            }

            grant = index.grants[position];
            int following = index.next is null ? position + 1 : index.next[position];
            if (position == exact)
            {
                exact = following;
            }
            else
            {
                allOfType = following;
            }

            return true;
        }
    }
}
