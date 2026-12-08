using Romdex.Client;
using Romdex.Core.Catalogue;

namespace Romdex.Core.Tests;

public class GameRomsTests
{
    private static readonly IReadOnlyList<CatalogueGameRelease> WildWorld =
    [
        new("", "japan", "2005-11-23", "Released", "DS"),
        new("", "north-america", "2005-12-05", "Released", "DS"),
        new("", "australia", "2005-12-08", "Released", "DS"),
        new("", "europe", "2006-03-31", "Released", "DS"),
        new("", "korea", "2007-12-06", "Released", "DS"),
    ];

    private static DumpInfo Dump(string name, string[] regions, DumpStatus status = DumpStatus.Missing, Guid? fileId = null, string[]? languages = null,
        DumpKind[]? kinds = null) =>
        new(Guid.NewGuid(), name, null, regions, languages ?? [], kinds ?? [], null, status, false, false,
            [new DumpFileInfo(name + ".nds", 1, null, null, "aa", fileId is { } id ? [new LibraryPlace(id, name + ".nds", null)] : [])]);

    private static GameCopy Copy(Guid fileId, string path, string[] regions, string check = "Unchecked") =>
        new(fileId, path, regions, [], "Name", check, null);

    [Fact]
    public void Each_region_the_catalogue_lists_is_a_rom_by_the_games_name()
    {
        var roms = GameRoms.Of("Animal Crossing: Wild World", WildWorld, [], [], null);

        Assert.Equal(["Animal Crossing: Wild World (USA)", "Animal Crossing: Wild World (Europe)", "Animal Crossing: Wild World (Japan)",
            "Animal Crossing: Wild World (Australia)", "Animal Crossing: Wild World (Korea)"], roms.Select(r => r.Name));
        Assert.Equal("2005-12-05", roms[0].Released);
        Assert.All(roms, r => Assert.Null(r.Dump));
        Assert.All(roms, r => Assert.False(r.Owned));
    }

    [Fact]
    public void A_dump_takes_the_place_of_each_region_it_is_of_and_a_region_the_catalogue_lacks_is_added()
    {
        var usa = Dump("Animal Crossing - Wild World (USA)", ["USA"]);
        var multi = Dump("Animal Crossing - Wild World (Japan, Korea)", ["Japan", "Korea"]);
        var china = Dump("Animal Crossing - Wild World (China)", ["China"]);

        var roms = GameRoms.Of("Animal Crossing: Wild World", WildWorld, [usa, multi, china], [], null);

        Assert.Equal(["Animal Crossing - Wild World (USA)", "Animal Crossing - Wild World (Japan, Korea)", "Animal Crossing - Wild World (China)",
            "Animal Crossing: Wild World (Europe)", "Animal Crossing: Wild World (Australia)"], roms.Select(r => r.Name));
        Assert.Equal("2005-11-23", roms[1].Released);
    }

    [Fact]
    public void A_world_dump_takes_the_place_of_every_region()
    {
        var roms = GameRoms.Of("Animal Crossing: Wild World", WildWorld, [Dump("Animal Crossing - Wild World (World)", ["World"])], [], null);

        Assert.Equal("Animal Crossing - Wild World (World)", Assert.Single(roms).Name);
    }

    [Fact]
    public void Only_the_latest_revision_is_listed_at_first_and_other_versions_are_asked_for()
    {
        var rev0 = Dump("Animal Crossing - Wild World (USA)", ["USA"]);
        var rev1 = Dump("Animal Crossing - Wild World (USA) (Rev 1)", ["USA"]);
        var demo = Dump("Animal Crossing - Wild World (USA) (Demo)", ["USA"], kinds: [DumpKind.Demo]);
        var european = Dump("Animal Crossing - Wild World (Europe) (En,Fr,De)", ["Europe"], languages: ["En", "Fr", "De"]);
        var southern = Dump("Animal Crossing - Wild World (Europe) (Es,It)", ["Europe"], languages: ["Es", "It"]);

        var roms = GameRoms.Of("Animal Crossing: Wild World", WildWorld, [rev0, rev1, demo, european, southern], [], null);

        Assert.Equal(["Animal Crossing - Wild World (USA) (Rev 1)", "Animal Crossing - Wild World (Europe) (En,Fr,De)", "Animal Crossing - Wild World (Europe) (Es,It)"],
            roms.Where(r => !r.Earlier).Where(r => r.Dump is not null).Select(r => r.Name));
        Assert.Equal(["Animal Crossing - Wild World (USA)", "Animal Crossing - Wild World (USA) (Demo)"], roms.Where(r => r.Earlier).Select(r => r.Name).Order());
        Assert.DoesNotContain(roms, r => r.Name == "Animal Crossing: Wild World (USA)");
    }

    [Fact]
    public void What_you_have_comes_first_and_an_earlier_revision_you_have_is_listed()
    {
        var file = Guid.NewGuid();
        var rev0 = Dump("Animal Crossing - Wild World (USA)", ["USA"], DumpStatus.Good, file);
        var rev1 = Dump("Animal Crossing - Wild World (USA) (Rev 1)", ["USA"]);

        var roms = GameRoms.Of("Animal Crossing: Wild World", WildWorld, [rev1, rev0], [Copy(file, "ds/acww.nds", ["north-america"], "Confirmed")], null);

        Assert.Equal("Animal Crossing - Wild World (USA)", roms[0].Name);
        Assert.True(roms[0].Owned);
        Assert.False(roms[0].Earlier);
        Assert.Single(roms[0].Copies);
        Assert.Equal("Animal Crossing - Wild World (USA) (Rev 1)", roms[1].Name);
    }

    [Fact]
    public void A_copy_no_dump_is_goes_under_its_catalogue_region_else_on_its_own()
    {
        var korean = Guid.NewGuid();
        var hack = Guid.NewGuid();
        var usa = Dump("Animal Crossing - Wild World (USA)", ["USA"]);

        var roms = GameRoms.Of("Animal Crossing: Wild World", WildWorld, [usa],
            [Copy(korean, "ds/acww (Korea).nds", ["korea"]), Copy(hack, "ds/acww (USA) [T-Es].nds", ["north-america"])], null);

        var korea = Assert.Single(roms, r => r.Name == "Animal Crossing: Wild World (Korea)");
        Assert.True(korea.Owned);
        Assert.Equal(korean, Assert.Single(korea.Copies).FileId);
        var own = Assert.Single(roms, r => r.Name == "acww (USA) [T-Es]");
        Assert.True(own.Owned);
        Assert.Equal(GameRomKind.Copy, own.Kind);
        Assert.Equal(GameRomKind.Region, korea.Kind);
        Assert.False(Assert.Single(roms, r => r.Dump == usa).Owned);
        Assert.Equal(2, roms.TakeWhile(r => r.Owned).Count());
    }

    [Fact]
    public void Updates_and_dlc_are_not_roms()
    {
        var update = Dump("Animal Crossing - Wild World (USA) (Update)", ["USA"], kinds: [DumpKind.Update]);

        var roms = GameRoms.Of("Animal Crossing: Wild World", WildWorld, [update], [], null);

        Assert.DoesNotContain(roms, r => r.Dump == update);
        Assert.Equal(5, roms.Count);
    }
}
