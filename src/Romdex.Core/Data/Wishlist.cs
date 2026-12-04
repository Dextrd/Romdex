namespace Romdex.Core.Data;

/// <summary>
/// A game one user would like but hasn't got: for later, when nothing can fetch it now or they'd rather wait, as
/// Melodex's songs and albums are. It goes by itself once the library has it.
/// </summary>
public class WishlistEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }

    /// <summary>The game on a platform, as the catalogue has it.</summary>
    public Guid? EditionId { get; set; }

    /// <summary>The catalogue's region wished for, such as <c>europe</c>; null for any you want.</summary>
    public string? Region { get; set; }

    /// <summary>Before the catalogue, the game on one system, as a DAT has it.</summary>
    public Guid? TitleId { get; set; }

    /// <summary>The one dump wished for, if one was chosen; else the game in every region you want, as Get asks for it.</summary>
    public Guid? DumpId { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
