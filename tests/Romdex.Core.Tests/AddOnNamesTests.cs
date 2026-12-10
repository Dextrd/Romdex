using Romdex.Contracts.Plugins.Retrieval;
using Romdex.Core.Catalogue;
using Romdex.Core.Downloads;

namespace Romdex.Core.Tests;

/// <summary>What a file's or an offer's name says of the update or DLC it is.</summary>
public sealed class AddOnNamesTests
{
    [Theory]
    [InlineData("Kite Story [01007EF00011E800][v786432].nsp", "01007EF00011E800")]
    [InlineData("UP9000-BCUS98174_00-THELASTOFUS00001-A0111-V0100.pkg", "BCUS98174")]
    [InlineData("UP9000-BCUS98174_00-TLOUDLC000000001.pkg", "UP9000BCUS9817400TLOUDLC000000001")]
    [InlineData("Kite Story (USA) [BLUS-30443] (Update 1.02).pkg", "BLUS30443")]
    public void A_name_s_title_IDs_are_read_however_they_re_written(string name, string id) =>
        Assert.Contains(id, AddOnNames.IdsIn(name));

    [Theory]
    [InlineData("Kite Story [01007EF00011E800][v786432].nsp", "v786432")]
    [InlineData("Kite Story (v1.02).cia", "1.2")]
    [InlineData("BCUS98174-A0111-V0100-PE.pkg", "01.11")]
    [InlineData("Kite Story (Update 1.02)", "v1.2")]
    public void A_name_s_version_is_read_however_it_s_written(string name, string version) =>
        Assert.True(AddOnNames.Says(name, version));

    [Fact]
    public void A_revision_isn_t_a_version_and_versions_order_by_their_numbers()
    {
        Assert.Empty(AddOnNames.VersionsIn("Kite Story (USA) (Rev 1)"));
        Assert.True(AddOnNames.Compare("v1.10", "v1.9") > 0);
        Assert.True(AddOnNames.Compare("01.11", "01.02") > 0);
    }

    [Fact]
    public void An_offer_for_an_update_is_taken_only_with_its_title_ID_and_version()
    {
        var update = new TargetAddOn("Update", "Kite Story", "v786432", ["01007EF00011E800"], []);
        Candidate Offer(string name) => new("1", name, "Somewhere");

        Assert.True(RetrievalSearch.Names(Offer("Kite Story [01007EF00011E800][v786432].nsp"), update));
        // The game, an older update, and a name that says nothing are passed over.
        Assert.False(RetrievalSearch.Names(Offer("Kite Story [01007EF00011E000][v0].nsp"), update));
        Assert.False(RetrievalSearch.Names(Offer("Kite Story [01007EF00011E800][v65536].nsp"), update));
        Assert.False(RetrievalSearch.Names(Offer("Kite Story.nsp"), update));
        // A DLC by its title ID alone.
        var dlc = new TargetAddOn("Dlc", "Kite Story", null, ["01007EF00011F001"], []);
        Assert.True(RetrievalSearch.Names(Offer("Kite Story Champions Pack [01007EF00011F001].nsp"), dlc));
    }
}
