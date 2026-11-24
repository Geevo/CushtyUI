// What more than one page makes its made-up data from: the cities people live in, and a hash that makes a list
// look random yet come out the same on every run.

internal static class SampleData
{
    /// <summary>Where the people of Lists live, and what the city field on Fields suggests.</summary>
    internal static readonly string[] Cities =
    [
        "Amsterdam", "Athens", "Barcelona", "Berlin", "Bristol", "Brussels", "Budapest", "Copenhagen", "Dublin",
        "Edinburgh", "Florence", "Geneva", "Hamburg", "Helsinki", "Krakow", "Lisbon", "London", "Lyon", "Madrid",
        "Manchester", "Milan", "Munich", "Naples", "Oslo", "Paris", "Porto", "Prague", "Reykjavik", "Riga", "Rome",
        "Seville", "Stockholm", "Tallinn", "Valencia", "Venice", "Vienna", "Vilnius", "Warsaw", "Zurich",
    ];

    /// <summary>A well-mixed number from an index (a multiply and two xor-shifts): Inbox's mail and Files' disk
    /// look random but are the same on every run.</summary>
    internal static uint Hash(int index)
    {
        uint hash = ((uint)index * 2654435761u) + 0x9E3779B9u;
        hash ^= hash >> 15;
        hash *= 0x2C1B3C6Du;
        hash ^= hash >> 12;
        return hash;
    }
}
