namespace Insgram_Manager.Domain.Entities;

/// <summary>
/// A saved rule that groups people by words in their name/bio and/or the age written in their bio.
/// </summary>
public class PeopleCategory : BaseEntity
{
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated words. A person matches when any of them is found.
    /// </summary>
    public string? Keywords { get; set; }

    public int? MinAge { get; set; }

    public int? MaxAge { get; set; }
}
