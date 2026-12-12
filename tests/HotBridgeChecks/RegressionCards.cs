using System.Text.Json;
using ChaosCardGenerator;

// Generator updates move cards between slots. Keep the affected regression inputs
// as AA's own card payloads. CoverageAudit always samples the installed generator.
internal static class RegressionCards
{
    private static readonly Dictionary<string, JsonElement> Recorded = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
        typeof(RegressionCards).Assembly.GetManifestResourceStream("RegressionCards.json")!)!;

    internal static GeneratedCard[] Pool(GeneratedCharacter character, int seed)
    {
        var generator = new RandomCardGenerator(character, seed);
        var cards = Enumerable.Range(0, 70).Select(_ => generator.Generate()).ToArray();
        for (int i = 0; i < cards.Length; i++)
            if (Recorded.TryGetValue($"{character}/{seed}/{i}", out var payload))
                cards[i] = CardTinkeringApi.DeserializeCard(payload.GetRawText());
        return cards;
    }

    internal static GeneratedCard At(GeneratedCharacter character, int seed, int slot)
    {
        if (Recorded.TryGetValue($"{character}/{seed}/{slot}", out var payload))
            return CardTinkeringApi.DeserializeCard(payload.GetRawText());
        var generator = new RandomCardGenerator(character, seed);
        for (int i = 0; i < slot; i++) generator.Generate();
        return generator.Generate();
    }
}
