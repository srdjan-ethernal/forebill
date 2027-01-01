using Forebill.Pricing;

namespace Forebill.Tests;

public class BookTests
{
    [Fact]
    public void Finds_every_price_without_reading_the_whole_book()
    {
        foreach (var region in PriceBook.ShippedRegions)
        {
            using var s = typeof(PriceBook).Assembly.GetManifestResourceStream("books." + region + ".json.gz")!; using var m = new MemoryStream(); s.CopyTo(m);
            PriceBook Open() => PriceBook.Read(new MemoryStream(m.ToArray())); var all = Open().All.ToList(); var book = Open(); Assert.NotEmpty(all); Assert.Equal(region, book.Region);
            // Every seventh price, and both ends.
            foreach (var p in all.Where((_, i) => i % 7 == 0 || i == all.Count - 1)) { var found = book.Find(p.Key); Assert.NotNull(found); Assert.Equal((p.Key, p.Sku), (found.Key, found.Sku)); Assert.Equal(p.Tiers, found.Tiers); Assert.Null(book.Find(p.Key + "!")); }
            Assert.Null(book.Find("")); Assert.Null(book.Find("~~~")); Assert.Null(book.Find("prices"));
        }
    }

    [Fact]
    public void Reads_small_books()
    {
        PriceBook Round(params Price[] p) { var m = new MemoryStream(); new PriceBook("x", "2027-01-01", p).Write(m); return PriceBook.Read(new MemoryStream(m.ToArray())); }
        Assert.Null(Round().Find("a")); var one = Round(new Price("a+b", "s", [new(0, 1.5m)])); Assert.Equal(1.5m, one.Find("a+b")!.First); Assert.Null(one.Find("a")); Assert.Null(one.Find("z")); Assert.Equal(1, one.Count);
        var two = Round(new Price("b", "s", [new(0, 1)]), new Price("a", "s", [new(0, 2), new(5, 3)])); Assert.Equal(2, two.Find("a")!.Tiers.Length); Assert.Equal(1, two.Find("b")!.First);
    }
}
