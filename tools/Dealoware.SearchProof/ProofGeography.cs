using System.Globalization;

namespace Dealoware.SearchProof;

/// <summary>
/// The made-up places of the data (spec §13.3): 20,000 cities spread over the states by their
/// weight, each with two ZIPs, so 40,000 ZIPs. A city's name is "Town n"; a ZIP is five digits.
/// No real address is used.
/// </summary>
public static class ProofGeography
{
    private static readonly double[] Cumulative;
    private static readonly int[] FirstCity;
    private static readonly int[] CityCount;

    static ProofGeography()
    {
        var weights = ProofDataSpec.StateWeights;
        var total = weights.Sum(w => w.Weight);
        Cumulative = new double[weights.Count];
        FirstCity = new int[weights.Count];
        CityCount = new int[weights.Count];
        var acc = 0.0;
        var assigned = 0;
        for (var s = 0; s < weights.Count; s++)
        {
            acc += weights[s].Weight / total;
            Cumulative[s] = acc;
            var count = s == weights.Count - 1
                ? ProofDataSpec.Cities - assigned
                : Math.Max(2, (int)Math.Round(ProofDataSpec.Cities * weights[s].Weight / total));
            FirstCity[s] = assigned;
            CityCount[s] = count;
            assigned += count;
        }
    }

    public static int Zips => ProofDataSpec.Cities * ProofDataSpec.ZipsPerCity;

    /// <summary>The state drawn by <paramref name="u"/> in [0, 1), by weight.</summary>
    public static int StateIndex(double u)
    {
        for (var s = 0; s < Cumulative.Length; s++)
        {
            if (u < Cumulative[s])
                return s;
        }

        return Cumulative.Length - 1;
    }

    public static string State(int stateIndex) => ProofDataSpec.StateWeights[stateIndex].State;

    /// <summary>The city drawn by <paramref name="u"/> in [0, 1) among the cities of a state.</summary>
    public static int CityOf(int stateIndex, double u) => FirstCity[stateIndex] + (int)(u * CityCount[stateIndex]);

    public static string CityName(int city) => "Town " + (city + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>The state of a city.</summary>
    public static string StateOfCity(int city)
    {
        var s = Array.FindLastIndex(FirstCity, f => f <= city);
        return State(s);
    }

    /// <summary>ZIP number <paramref name="zip"/> of 40,000: two for each city, in city order.</summary>
    public static string ZipCode(int zip) => (10000 + zip).ToString("D5", CultureInfo.InvariantCulture);

    /// <summary>The ZIP drawn by <paramref name="u"/> in [0, 1) among the ZIPs of a city.</summary>
    public static string ZipOf(int city, double u) => ZipCode(city * ProofDataSpec.ZipsPerCity + (int)(u * ProofDataSpec.ZipsPerCity));
}
