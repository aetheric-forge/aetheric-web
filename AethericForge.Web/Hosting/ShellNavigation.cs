namespace AethericForge.Web.Hosting;

/// <summary>A Campus directory entry. Backend institutions have no workspace route.</summary>
public sealed record InstitutionNavigation(string Id, string Name, string Description, string? Route,
    bool PublicFacing = false);

/// <summary>What the shell actually hosts, so navigation never links to a disabled route.</summary>
public sealed record ShellNavigation(bool FullCampus, IReadOnlySet<string> EnabledModules)
{
    // Presentation metadata for the current module contract. EnabledModules comes from
    // successfully loaded modules, not merely the set of modules built into the image.
    private static readonly InstitutionNavigation[] ModuleDirectory =
    [
        new("library", "Library", "Develop and share authoritative knowledge.", "/library"),
        new("archive", "Archive", "Preserve and retrieve durable records and artifacts.", null),
        new("decisions", "Decisions", "Develop proposals and record institutional decisions.", "/decisions"),
        new("world-forge", "World Forge", "Create and steward worlds together.", "/world-forge"),
        new("parallel-you", "Parallel You", "Personal reflection, planning and development.", "/parallel-you", true)
    ];

    private static readonly InstitutionNavigation[] CampusFacilities =
    [
        new("registry", "Registry", "Institutional identity and membership.", null),
        new("post-office", "Post Office", "Institutional communication and dispatch.", null),
        new("workbench", "Workbench", "Staging and preparation of institutional work.", null)
    ];

    public bool HasModule(string id) => EnabledModules.Contains(id);

    public IEnumerable<InstitutionNavigation> PublicInstitutions =>
        ModuleDirectory.Where(entry => entry.PublicFacing && HasModule(entry.Id));

    public IEnumerable<InstitutionNavigation> CampusInstitutions => FullCampus
        ? ModuleDirectory.Where(entry => HasModule(entry.Id)).Concat(CampusFacilities)
        : [];

    public bool IsCampusPath(string path)
    {
        var firstSegment = path.Split('?', '#')[0].TrimStart('/').Split('/')[0].ToLowerInvariant();
        return FullCampus && firstSegment is "campus" or "campus-workshop" or "talent" or "operations";
    }
}
