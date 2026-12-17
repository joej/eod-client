// SPDX-License-Identifier: GPL-3.0-or-later

using DaocAssets.Library;

namespace DaocAssets.Tests;

public class CreationNamesTests
{
    // names.dat's layout, with our own parts.
    private const string Names =
        "[troll-first]\r\nba\r\ngro\r\n[troll-second]\r\nr\r\n\r\n[troll-third]\r\nuk\r\nik\r\n" +
        "[kobold-first]\r\nzi\r\n[kobold-second]\r\np\r\n";

    [Fact]
    public void ANameIsOnePartFromEachSectionCapitalised()
    {
        CreationNames names = CreationNames.Parse(Names);
        var seen = new HashSet<string>();
        var rng = new Random(1);
        for (int i = 0; i < 200; i++)
            seen.Add(names.Random(6, rng)!);
        Assert.Equal(new HashSet<string> { "Baruk", "Barik", "Groruk", "Grorik" }, seen);
    }

    [Fact]
    public void ARaceWithoutAllThreeSectionsHasNoNames()
    {
        CreationNames names = CreationNames.Parse(Names);
        Assert.True(names.Has(6));
        Assert.False(names.Has(8));
        Assert.Null(names.Random(8, new Random(1)));
        Assert.Null(names.Random(99, new Random(1)));
        Assert.Null(CreationNames.Empty.Random(6, new Random(1)));
    }

    [Fact]
    public void NamesTheServerWouldRefuseAreNeverOffered()
    {
        // "a" + "b" + "" can't happen (blank lines are skipped), but two-letter names can: they're retried away.
        CreationNames names = CreationNames.Parse("[elf-first]\na\nlo\n[elf-second]\nb\n[elf-third]\nx\n-q\n");
        var rng = new Random(3);
        for (int i = 0; i < 100; i++)
        {
            string name = names.Random(11, rng)!;
            Assert.True(CreationNames.IsAcceptable(name), name);
        }
    }

    [Theory]
    [InlineData("Abc", true)]
    [InlineData("Ab", false)]
    [InlineData("abc", false)]
    [InlineData("Ab-c", false)]
    [InlineData("Abé", false)]
    public void TheServersNameRule(string name, bool ok) => Assert.Equal(ok, CreationNames.IsAcceptable(name));
}
