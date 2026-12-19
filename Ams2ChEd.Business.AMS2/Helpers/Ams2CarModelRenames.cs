namespace Ams2ChEd.Business.AMS2.Helpers
{
    /// <summary>
    /// Car models AMS2 renamed. Build 6B255D25 (v1.7) added a 1989 Formula Classic generation as
    /// Gen3 and moved the cars up a generation, files and all: the old Gen3 (1990) cars are now
    /// formula_classic_g4m1-g4m4, the old Gen4 (1991) cars formula_classic_g5m1-g5m3. Artwork made
    /// before then names its car by the old name, and still fits the car under its new one.
    /// </summary>
    public static class Ams2CarModelRenames
    {
        private static readonly Dictionary<string, string> NewNameByOldName = new(StringComparer.OrdinalIgnoreCase)
        {
            ["formula_classic_g4m1"] = "formula_classic_g5m1",
            ["formula_classic_g4m2"] = "formula_classic_g5m2",
            ["formula_classic_g4m3"] = "formula_classic_g5m3",
            ["formula_classic_g3m1"] = "formula_classic_g4m1",
            ["formula_classic_g3m2"] = "formula_classic_g4m2",
            ["formula_classic_g3m3"] = "formula_classic_g4m3",
            ["formula_classic_g3m4"] = "formula_classic_g4m4",
        };

        /// <summary>The model's name since the rename, null when it was not renamed.</summary>
        public static string NewName(string oldName) =>
            oldName != null && NewNameByOldName.TryGetValue(oldName, out var renamed) ? renamed : null;

        /// <summary>
        /// Whether artwork painted for <paramref name="artworkCar"/> fits <paramref name="raceCar"/>:
        /// the same model, or the model the artwork's car was renamed to. An old name is still a
        /// model of its own, so artwork naming it is taken for both.
        /// </summary>
        public static bool ArtworkFits(string artworkCar, string raceCar)
        {
            if (string.Equals(artworkCar, raceCar, StringComparison.OrdinalIgnoreCase))
                return true;
            return artworkCar != null && NewNameByOldName.TryGetValue(artworkCar, out var renamed)
                && string.Equals(renamed, raceCar, StringComparison.OrdinalIgnoreCase);
        }
    }
}
