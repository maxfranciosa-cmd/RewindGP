using Ams2ChEd.Business.AMS2.Helpers;
using Ams2ChEd.Business.AMS2.PakPatching;
using Ams2ChEd.Business.AMS2.PakPatching.Contracts;
using AMS2ChEd.Business.AMS2.Models;
using AMS2ChEd.Business.AMS2.Storage.Contracts;
using AMS2ChEd.Business.GameLogic.Contracts;
using AMS2ChEd.Business.Helpers;
using AMS2ChEd.Business.Models;
using AMS2ChEd.Business.Models.Concrete;
using SixLabors.ImageSharp;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Image = SixLabors.ImageSharp.Image;

namespace Ams2ChEd.Business.AMS2.Services
{
    /// <summary>
    /// Service for generating AMS2 livery XML files, custom AI files, and helmet/visor DDS textures
    /// </summary>
    public class Ams2LiveryService
    {
        private readonly IEnumerable<Ams2DriverData> driversData;
        private readonly int seasonYear;
        private readonly string ams2Class;
        private readonly Dictionary<string, Ams2TeamEntry> teamsDict;
        private readonly Dictionary<string, Ams2DriverData> driversDict;
        private readonly IReadOnlyList<(string Model, int Slots)> modelCapacities;
        private readonly bool aiRatingsVariation;
        private readonly IVehicleLiverySlotPatcher slotPatcher;
        private readonly bool distinctOverrideTextures;
        private readonly IReadOnlyDictionary<string, HelmetEra> helmetEraByCarModel;
        private readonly ILiveryKitLoader liveryKits;

        /// <summary>
        /// Initialize the LiveryService
        /// </summary>
        /// <param name="driversJsonPath">Path to drivers.json</param>
        /// <param name="seasonJsonPath">Path to season.json</param>
        /// <param name="ddsComposerFunction">Function to compose DDS files: (baseHelmetPath, sponsorPath, outputPath) => outputPath</param>
        /// <param name="modelCapacities">Ordered (model, slots) list for this class, or null if uncapped</param>
        /// <param name="slotPatcher">
        /// Optional: if provided, a model that would otherwise overflow to a sibling model (see
        /// SlotCapacityAllocator) is first offered a chance to have its own AMS2 game files
        /// patched with extra livery slots instead - see PakPatching\Ams2VehicleLiverySlotPatcher.
        /// Left null by season-authoring tools (e.g. SeasonPackCreator's PerformanceCalibrationService)
        /// that intentionally never touch a live AMS2 install.
        /// </param>
        /// <param name="distinctOverrideTextures">
        /// Give the textures of a race with a livery override their own names (see
        /// SeasonPackExportFiles.OverrideTextureTag), so they can sit beside the base ones - for a
        /// season export, which holds every race's textures at once. Off for the per-race files
        /// written into the game before a race, which only ever hold one race.
        /// </param>
        /// <param name="helmetEraByCarModel">
        /// Car models whose drivers wear a different helmet model from the one the season's year
        /// implies (ICarModelCapacityLoader.GetHelmetErasForClass). Null: the year decides for every car.
        /// </param>
        /// <param name="liveryKits">
        /// The app's template kits, for teams with a generic_livery and no season-pack artwork.
        /// Null: such teams get the solid-colour fallback, as before kits existed.
        /// </param>
        public Ams2LiveryService(
            int seasonYear,
            string ams2Class,
            IEnumerable<Ams2DriverData> driversData,
            IEnumerable<Ams2TeamEntry> teamsData,
            IReadOnlyList<(string Model, int Slots)> modelCapacities = null,
            bool aiRatingsVariation = true,
            IVehicleLiverySlotPatcher slotPatcher = null,
            bool distinctOverrideTextures = false,
            IReadOnlyDictionary<string, HelmetEra> helmetEraByCarModel = null,
            ILiveryKitLoader liveryKits = null)
        {
            this.liveryKits = liveryKits;

            this.driversData = driversData;
            this.seasonYear = seasonYear;
            this.teamsDict = teamsData.ToDictionary(t => t.TeamId);
            this.ams2Class = ams2Class;
            this.modelCapacities = modelCapacities;
            this.aiRatingsVariation = aiRatingsVariation;
            this.slotPatcher = slotPatcher;
            this.distinctOverrideTextures = distinctOverrideTextures;
            this.helmetEraByCarModel = helmetEraByCarModel;

            // Create driver lookup dictionary
            driversDict = driversData.ToDictionary(d => d.DriverId, d => (Ams2DriverData)d);
        }

        /// <summary>
        /// Generate all outputs for a specific race using AMS2 folder structure
        /// </summary>
        /// <param name="raceId">The race ID</param>
        /// <param name="raceEntryList">List of entries with team and driver assignments</param>
        /// <param name="seasonDirectory">Season directory (e.g., Seasons/1996) containing static_assets/, car_liveries/, helmet_sponsors/</param>
        /// <param name="ams2RootDirectory">Root AMS2 directory (contains UserData and Vehicles folders) - all outputs go here</param>
        /// <param name="playerData">Optional player data (if a driver is the player)</param>
        public void GenerateRaceFiles(
            int raceId,
            List<EntryListEntry> raceEntryList,
            string seasonDirectory,
            string ams2RootDirectory)
        {
            GenerateLiveriesOnly(raceId, raceEntryList, seasonDirectory, ams2RootDirectory);
            GenerateCustomAiOnly(raceId, raceEntryList, ams2RootDirectory);
        }

        /// <summary>
        /// Generate only the livery XMLs, car liveries, and helmets for a specific race (no CustomAI roster)
        /// </summary>
        public void GenerateLiveriesOnly(
            int raceId,
            List<EntryListEntry> raceEntryList,
            string seasonDirectory,
            string ams2RootDirectory)
        {
            // Copy static assets AS-IS from season/static_assets to AMS2
            CopyStaticAssets(seasonDirectory, ams2RootDirectory);

            string vehiclesOverridesPath = Path.Combine(ams2RootDirectory, "Vehicles", "Textures", "CustomLiveries", "Overrides");

            // Generate livery XMLs, copy car liveries, and generate helmets
            GenerateLiveryXmlsAMS2(raceId, raceEntryList, vehiclesOverridesPath, seasonDirectory, ams2RootDirectory);
        }

        /// <summary>
        /// Generate only the custom AI roster XML for a specific race (no liveries)
        /// </summary>
        public void GenerateCustomAiOnly(
            int raceId,
            List<EntryListEntry> raceEntryList,
            string ams2RootDirectory)
        {
            string customAiPath = Path.Combine(ams2RootDirectory, "UserData", "CustomAIDrivers", $"{ams2Class}.xml");

            // Ensure directory exists
            Directory.CreateDirectory(Path.GetDirectoryName(customAiPath));

            GenerateCustomAiXml(raceId, raceEntryList, customAiPath);
        }

        /// <summary>
        /// Exports a whole season as a standalone livery pack in <paramref name="outputDirectory"/>,
        /// laid out like the AMS2 folder it's meant to be copied into.
        ///
        /// A livery override reuses its driver's slot (the in-game livery XML is rewritten for each
        /// race), so the XMLs can't hold every race at once: every race's textures go into the
        /// shared tree side by side (override ones tagged, see distinctOverrideTextures), while each
        /// race's livery XMLs and Custom AI roster are kept in its own folder under the race-setups
        /// folder. The first race's set is also installed in the tree itself, and a .bat swaps in
        /// any other race's set.
        /// </summary>
        public SeasonPackExportResult ExportSeasonPack(
            IReadOnlyList<(Race Race, List<EntryListEntry> EntryList)> races,
            string seasonDirectory,
            string outputDirectory)
        {
            if (races.Count == 0)
                throw new ArgumentException("the season has no races", nameof(races));

            Directory.CreateDirectory(outputDirectory);
            CopyStaticAssets(seasonDirectory, outputDirectory);

            string vehiclesOverridesPath = Path.Combine(outputDirectory, "Vehicles", "Textures", "CustomLiveries", "Overrides");
            string setupsFolderName = SeasonPackExportFiles.SetupsFolderName(seasonYear);
            string setupsPath = Path.Combine(outputDirectory, setupsFolderName);

            var raceFolders = new List<string>();
            var modelsByRaceFolder = new Dictionary<string, IReadOnlyCollection<string>>();

            for (int i = 0; i < races.Count; i++)
            {
                var (race, entryList) = races[i];
                string raceFolderName = SeasonPackExportFiles.RaceFolderName(i + 1, race.RaceName);
                string raceFolder = Path.Combine(setupsPath, raceFolderName);
                Console.WriteLine($"Exporting {raceFolderName}");

                // textures land in the shared tree; the livery XMLs written there are this race's...
                var models = GenerateLiveryXmlsAMS2(race.RaceId, entryList, vehiclesOverridesPath, seasonDirectory, outputDirectory);

                // ...and are kept with the race, as the next race rewrites them
                foreach (var model in models)
                {
                    string target = RaceSetupLiveryXmlPath(raceFolder, model);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    CopyFileOverwrite(Path.Combine(vehiclesOverridesPath, model, $"{model}.xml"), target);
                }

                string customAiPath = Path.Combine(raceFolder, "UserData", "CustomAIDrivers", $"{ams2Class}.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(customAiPath));
                GenerateCustomAiXml(race.RaceId, entryList, customAiPath);

                raceFolders.Add(raceFolderName);
                modelsByRaceFolder[raceFolderName] = models;
            }

            // A car model one race doesn't use (overflow from slot capacity can differ race to
            // race) gets an empty override file in that race's set, so choosing a race always
            // replaces every livery XML the pack installs - nothing left over from the last choice.
            var allModels = modelsByRaceFolder.Values.SelectMany(m => m).Distinct().ToList();
            foreach (var (raceFolderName, models) in modelsByRaceFolder)
            {
                foreach (var model in allModels.Except(models))
                {
                    string target = RaceSetupLiveryXmlPath(Path.Combine(setupsPath, raceFolderName), model);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    new XDocument(new XElement("USER_OVERRIDES")).Save(target);
                }
            }

            // the first race is what's installed out of the box
            CopyDirectory(Path.Combine(setupsPath, raceFolders[0]), outputDirectory);

            string selectorScriptName = SeasonPackExportFiles.SelectorScriptName(seasonYear);
            File.WriteAllText(Path.Combine(outputDirectory, selectorScriptName),
                SeasonPackExportFiles.BuildSelectorScript(seasonYear, setupsFolderName), Encoding.ASCII);
            File.WriteAllText(Path.Combine(outputDirectory, SeasonPackExportFiles.ReadmeName(seasonYear)),
                SeasonPackExportFiles.BuildReadme(seasonYear, ams2Class, raceFolders, setupsFolderName, selectorScriptName), Encoding.UTF8);

            return new SeasonPackExportResult
            {
                OutputDirectory = outputDirectory,
                RaceCount = races.Count,
                SelectorScriptName = selectorScriptName
            };
        }

        private static string RaceSetupLiveryXmlPath(string raceFolder, string carModel) =>
            Path.Combine(raceFolder, "Vehicles", "Textures", "CustomLiveries", "Overrides", carModel, $"{carModel}.xml");

        /// <summary>See distinctOverrideTextures: empty outside a season export, or at a race without an override.</summary>
        private string OverrideTextureTag(Ams2TeamEntry team, int raceId) =>
            distinctOverrideTextures ? SeasonPackExportFiles.OverrideTextureTag(team.LiveryOverrides, raceId) : string.Empty;

        /// <summary>
        /// Copy static assets from season/static_assets to AMS2 root directory
        /// </summary>
        private void CopyStaticAssets(string seasonDirectory, string ams2RootDirectory)
        {
            string staticAssetsPath = Path.Combine(seasonDirectory, "static_assets");

            if (!Directory.Exists(staticAssetsPath))
            {
                Console.WriteLine($"Warning: static_assets directory not found: {staticAssetsPath}");
                return;
            }

            Console.WriteLine($"Copying static assets from: {staticAssetsPath}");
            Console.WriteLine($"                       to: {ams2RootDirectory}");

            // Some packs and skin-pack imports misspell the top folder as "veichles": AMS2 only
            // reads "Vehicles", so whatever is under the misspelling goes there.
            Directory.CreateDirectory(ams2RootDirectory);
            foreach (string file in Directory.GetFiles(staticAssetsPath))
                CopyFileOverwrite(file, Path.Combine(ams2RootDirectory, Path.GetFileName(file)));
            foreach (string dir in Directory.GetDirectories(staticAssetsPath))
            {
                string name = Path.GetFileName(dir);
                if (string.Equals(name, "veichles", StringComparison.OrdinalIgnoreCase))
                    name = "Vehicles";
                CopyDirectory(dir, Path.Combine(ams2RootDirectory, name));

                // A pack made before AMS2 renamed a car keeps that car's files (suits, rims) in the
                // folder of its old name, now another car's; the livery XML finds them relative to
                // the folder of the car it is for, so they also go under the new name.
                string overridesPath = Path.Combine(dir, "Textures", "CustomLiveries", "Overrides");
                if (string.Equals(name, "Vehicles", StringComparison.OrdinalIgnoreCase) && Directory.Exists(overridesPath))
                {
                    foreach (string modelDir in Directory.GetDirectories(overridesPath))
                    {
                        string newName = Ams2CarModelRenames.NewName(Path.GetFileName(modelDir));
                        if (newName != null)
                            CopyDirectory(modelDir, Path.Combine(ams2RootDirectory, "Vehicles", "Textures", "CustomLiveries", "Overrides", newName));
                    }
                }
            }

            Console.WriteLine("Static assets copied successfully");
        }

        /// <summary>
        /// Copies a file, overwriting the destination even if it was left read-only by a previous
        /// copy (Win32's CopyFileEx refuses to overwrite a read-only destination despite bOverwrite=TRUE).
        /// </summary>
        private static void CopyFileOverwrite(string sourcePath, string destPath)
        {
            if (File.Exists(destPath))
            {
                var attributes = File.GetAttributes(destPath);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(destPath, attributes & ~FileAttributes.ReadOnly);
                }
            }

            File.Copy(sourcePath, destPath, overwrite: true);
        }

        /// <summary>
        /// Recursively copy directory contents
        /// </summary>
        private void CopyDirectory(string sourceDir, string destDir)
        {
            // Create destination directory if it doesn't exist
            Directory.CreateDirectory(destDir);

            // Copy all files
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string fileName = Path.GetFileName(file);
                string destFile = Path.Combine(destDir, fileName);
                CopyFileOverwrite(file, destFile);
                Console.WriteLine($"  Copied: {fileName}");
            }

            // Recursively copy subdirectories
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string dirName = Path.GetFileName(subDir);
                string destSubDir = Path.Combine(destDir, dirName);
                CopyDirectory(subDir, destSubDir);
            }
        }

        /// <summary>
        /// Clean up files in temporary_textures that don't match the current season year
        /// </summary>
        private void CleanupOldSeasonFiles(string temporaryTexturesPath, int currentSeasonYear)
        {
            if (!Directory.Exists(temporaryTexturesPath))
                return;

            string seasonSuffix = $"_{currentSeasonYear}.dds";
            var filesToDelete = Directory.GetFiles(temporaryTexturesPath, "*.dds")
                .Where(f => !f.EndsWith(seasonSuffix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            // Generic liveries' number sheets and generic helmets of other seasons, and their cache keys
            filesToDelete.AddRange(Directory.GetFiles(temporaryTexturesPath, "*_numbers_*.png")
                .Concat(Directory.GetFiles(temporaryTexturesPath, "*_generic_*.png"))
                .Where(f => !f.EndsWith($"_{currentSeasonYear}.png", StringComparison.OrdinalIgnoreCase)));
            filesToDelete.AddRange(Directory.GetFiles(temporaryTexturesPath, "*.key")
                .Where(f => !f.EndsWith($"_{currentSeasonYear}.dds.key", StringComparison.OrdinalIgnoreCase)
                         && !f.EndsWith($"_{currentSeasonYear}.png.key", StringComparison.OrdinalIgnoreCase)));

            foreach (var file in filesToDelete)
            {
                try
                {
                    File.Delete(file);
                    Console.WriteLine($"Deleted old season file: {Path.GetFileName(file)}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Warning: Could not delete {Path.GetFileName(file)}: {ex.Message}");
                }
            }

            if (filesToDelete.Count > 0)
            {
                Console.WriteLine($"Cleaned up {filesToDelete.Count} old season file(s) from temporary_textures");
            }


        }

        /// <summary>
        /// The helmet model drivers of this car wear: the car's own when it declares one,
        /// otherwise the one the season's year implies.
        /// </summary>
        private HelmetEra HelmetEraFor(string carModel) =>
            carModel != null && helmetEraByCarModel != null && helmetEraByCarModel.TryGetValue(carModel, out var era)
                ? era
                : HelmetPicker.EraForYear(seasonYear);

        private void ProcessDriverHelmetVisor(
            string driverId,
            Ams2TeamEntry team,
            string carModel,
            string helmetSponsors,
            string visorSponsors,
            Dictionary<string, string> driverSpecificHelmet,
            string outputDirectory,
            string seasonDirectory,
            string textureTag = "")
        {
            string baseHelmetFile;
            string baseVisorFile;


            // Use AI driver's helmet and visor (resolve relative to baseHelmetLiveriesDirectory)
            if (string.IsNullOrEmpty(driverId) || !driversDict.TryGetValue(driverId, out var driver)) return;

            // Get baseHelmet and baseVisor for the helmet model this car's drivers wear. A driver
            // with no design for that model gets its plain default helmet, never another model's
            // texture (which would be laid out for a different shell).
            var helmetEra = HelmetEraFor(carModel);
            var baseHelmetFileToPick = HelmetPicker.PickHelmetFile(driver, helmetEra);
            var baseVisorFileToPick = HelmetPicker.PickVisorFile(driver, helmetEra);

            // No design of their own for this model (baked data, no season pack): their generic
            // design in their colours, before the plain default. The visor stays the default one.
            if (string.IsNullOrEmpty(baseHelmetFileToPick) && driver.GenericHelmet != null)
                baseHelmetFileToPick = GenerateGenericHelmet(driverId, driver.GenericHelmet, helmetEra, outputDirectory);

            baseHelmetFileToPick = string.IsNullOrEmpty(baseHelmetFileToPick) ? HelmetPicker.DefaultBaseHelmetFile(helmetEra) : baseHelmetFileToPick;
            baseVisorFileToPick = string.IsNullOrEmpty(baseVisorFileToPick) ? HelmetPicker.DefaultBaseVisorFile(helmetEra) : baseVisorFileToPick;

            baseHelmetFile = Path.IsPathRooted(baseHelmetFileToPick)
                    ? baseHelmetFileToPick
                    : Path.Combine(seasonDirectory, baseHelmetFileToPick);

            baseVisorFile = baseVisorFileToPick == string.Empty || Path.IsPathRooted(baseVisorFileToPick)
                    ? baseVisorFileToPick
                    : Path.Combine(seasonDirectory, baseVisorFileToPick);

            // New naming format: [driver_id]_[team_id]_[seasonYear].dds
            string helmetOutputFilename = $"{driverId}_{team.TeamId}{textureTag}_{seasonYear}.dds";
            string visorOutputFilename = $"{driverId}_{team.TeamId}{textureTag}_{seasonYear}_visor.dds";
            string outputHelmetPath = Path.Combine(outputDirectory, helmetOutputFilename);
            string outputVisorPath = Path.Combine(outputDirectory, visorOutputFilename);

            // Resolve sponsor paths relative to seasonDirectory
            string resolvedHelmetSponsors = string.IsNullOrEmpty(helmetSponsors)
                ? null
                : (Path.IsPathRooted(helmetSponsors)
                    ? helmetSponsors
                    : Path.Combine(seasonDirectory, helmetSponsors));

            string resolvedVisorSponsors = string.IsNullOrEmpty(visorSponsors)
                ? null
                : (Path.IsPathRooted(visorSponsors)
                    ? visorSponsors
                    : Path.Combine(seasonDirectory, visorSponsors));

            if (driverSpecificHelmet != null && driverSpecificHelmet.ContainsKey(driverId))
            {
                // Just copy the specific helmet file
                var specificHelmetFile = driverSpecificHelmet[driverId];
                specificHelmetFile = Path.IsPathRooted(specificHelmetFile)
                    ? specificHelmetFile
                    : Path.Combine(seasonDirectory, specificHelmetFile);

                if (File.Exists(specificHelmetFile))
                {
                    CopyFileOverwrite(specificHelmetFile, outputHelmetPath);
                    Console.WriteLine($"  Copied helmet: {helmetOutputFilename}");
                }
                else
                {
                    Console.WriteLine($"Warning: Specific helmet file not found: {specificHelmetFile}");
                }
            }
            else if (!string.IsNullOrEmpty(resolvedHelmetSponsors) || Path.GetExtension(baseHelmetFile) != ".dds")
            {
                if (File.Exists(baseHelmetFile))
                {
                    DdsTextureComposer.Compose(baseHelmetFile, resolvedHelmetSponsors, outputHelmetPath);
                    Console.WriteLine($"  Generated helmet: {helmetOutputFilename}");
                }
                else
                {
                    Console.WriteLine($"Warning: Base helmet file not found: {baseHelmetFile}");
                }
            }
            else if (!string.IsNullOrEmpty(baseHelmetFile))
            {
                // Just copy the base helmet if no sponsors
                if (File.Exists(baseHelmetFile))
                {
                    CopyFileOverwrite(baseHelmetFile, outputHelmetPath);
                    Console.WriteLine($"  Copied helmet: {helmetOutputFilename}");
                }
                else
                {
                    Console.WriteLine($"Warning: Base helmet file not found: {baseHelmetFile}");
                }
            }


            // Generate visor
            if (!string.IsNullOrEmpty(resolvedVisorSponsors))
            {
                if (!string.IsNullOrEmpty(baseVisorFile))
                {
                    if (File.Exists(baseVisorFile))
                    {
                        DdsTextureComposer.Compose(baseVisorFile, resolvedVisorSponsors, outputVisorPath);
                        Console.WriteLine($"  Generated visor: {visorOutputFilename}");
                    }
                    else
                    {
                        Console.WriteLine($"Warning: Base visor file not found: {baseVisorFile}");
                    }
                }
            }
            else if (!string.IsNullOrEmpty(baseVisorFile))
            {
                if (Path.GetExtension(baseVisorFile) == ".dds")
                {
                    // Just copy the base visor if no sponsors
                    if (File.Exists(baseVisorFile))
                    {
                        CopyFileOverwrite(baseVisorFile, outputVisorPath);
                        Console.WriteLine($"  Copied visor: {visorOutputFilename}");
                    }
                    else
                    {
                        Console.WriteLine($"Warning: Base visor file not found: {baseVisorFile}");
                    }
                }
                else if (File.Exists(baseVisorFile))
                {
                    DdsTextureComposer.Compose(baseVisorFile, null, outputVisorPath);
                }
                else
                {
                    Console.WriteLine($"Warning: Base visor file not found: {baseVisorFile}");
                }
            }
        }

        /// <summary>
        /// The BASELIVERY of the team's livery in the installed pack of the season its body was
        /// borrowed from (Seasons/&lt;year&gt;/liveries_xml/&lt;team_id&gt;.xml), else in that year's
        /// shipped cosmetics, or null when neither has XML for the team (then the kit's own base
        /// stays). For saves merged before the merge kept it (Ams2TeamEntry.BorrowedBaseLivery).
        /// </summary>
        private static string BorrowedBaseLivery(string seasonDirectory, int sourceYear, string teamId)
        {
            string sourceXmlPath = Path.GetFullPath(Path.Combine(seasonDirectory, "..", sourceYear.ToString(), "liveries_xml", $"{teamId}.xml"));
            if (!File.Exists(sourceXmlPath))
            {
                // a baked year keeps its XML in the cosmetics the app ships
                var cosmeticsTeams = SeasonCosmeticsFiles.Read(sourceYear)?.Teams;
                return cosmeticsTeams != null && cosmeticsTeams.TryGetValue(teamId, out var cosmeticsTeam)
                    ? BakedSeasonMerge.BaseLiveryOf(cosmeticsTeam?.LiveryXml)
                    : null;
            }

            try
            {
                string baseLivery = XDocument.Load(sourceXmlPath).Root?.Element("LIVERY_OVERRIDE")?.Attribute("BASELIVERY")?.Value;
                return string.IsNullOrWhiteSpace(baseLivery) ? null : baseLivery;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning: could not read {sourceXmlPath}: {ex.Message}");
                return null;
            }
        }

        private void CopyAsDDS(string filePath, string seasonDirectory, string carModelDirectory, string destFileName = null)
        {
            // Resolve the source path (relative to seasonDirectory)
            string sourcePath = Path.IsPathRooted(filePath)
                ? filePath
                : Path.Combine(seasonDirectory, filePath);

            if (!File.Exists(sourcePath))
            {
                Console.WriteLine($"Warning: Car livery file not found: {sourcePath}");
                return;
            }

            // Destination is just the filename (unless given) in the car model directory
            string fileName = destFileName ?? Path.GetFileName(sourcePath);
            string destPath = Path.Combine(carModelDirectory, fileName);

            // When filePath is already an absolute path pointing into carModelDirectory itself
            // (e.g. the calibration tool works directly against in-place project assets rather than
            // a separate season directory), source and destination resolve to the same file - nothing to do.
            if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (Path.GetExtension(sourcePath) == ".dds")
            {
                CopyFileOverwrite(sourcePath, destPath);
                Console.WriteLine($"  Copied car livery: {fileName}");
            }
            else
            {
                DdsTextureComposer.Compose(sourcePath, null, destPath);
                Console.WriteLine($"  Copied car livery: {fileName} as {destPath}");
            }
        }

        /// <summary>
        /// Groups race entries by AMS2 car model (per driver slot) and resolves slot-capacity
        /// overflow/redirection, in the exact order <see cref="GenerateLiveryXmlsAMS2"/> processes
        /// them - shared with <see cref="GetPlayerCarSelection"/> so the sequential livery numbers
        /// handed out here and the ones AMS2 actually gets written into the game files can never
        /// disagree.
        /// </summary>
        private Dictionary<string, List<(EntryListEntry entry, Ams2TeamEntry team, int driverNumber, bool forceSolidColourFallback)>> BuildFinalEntriesByCarModel(
            int raceId,
            List<EntryListEntry> raceEntryList,
            string ams2RootDirectory)
        {
            // Group entries by car model, per driver slot (driver1/driver2 may use different models),
            // while also tracking each slot's original position for deterministic overflow ordering.
            var allItems = new List<SlotCapacityAllocator.Item<(EntryListEntry entry, Ams2TeamEntry team, int driverNumber)>>();
            int sequenceIndex = 0;

            foreach (var entry in raceEntryList)
            {
                Ams2TeamEntry team;
                if (!teamsDict.TryGetValue(entry.TeamId, out team)) continue;

                if (!string.IsNullOrEmpty(entry.Driver1Id))
                {
                    string carModel1 = team.Ams2Car;
                    allItems.Add(new SlotCapacityAllocator.Item<(EntryListEntry, Ams2TeamEntry, int)>
                    {
                        Model = carModel1,
                        SequenceIndex = sequenceIndex++,
                        Payload = (entry, team, 1)
                    });
                }

                if (!string.IsNullOrEmpty(entry.Driver2Id))
                {
                    string carModel2 = team.Ams2Car;
                    allItems.Add(new SlotCapacityAllocator.Item<(EntryListEntry, Ams2TeamEntry, int)>
                    {
                        Model = carModel2,
                        SequenceIndex = sequenceIndex++,
                        Payload = (entry, team, 2)
                    });
                }
            }

            // Before falling back to cross-model redirection for any model that would overflow
            // its declared capacity, offer the slot patcher a chance to raise that model's own
            // AMS2 game files to the slot count this race actually needs - if it succeeds, the
            // allocator below sees no overflow for that model at all, so no redirection/solid-
            // colour fallback happens for those entries. Failures here (install/pak not found,
            // unrecognized format, patch error) leave effectiveCapacities untouched, so today's
            // redirect-to-sibling-model behavior remains the safety net.
            var requiredCountsByModel = allItems.GroupBy(i => i.Model).ToDictionary(g => g.Key, g => g.Count());
            var effectiveCapacities = EffectiveCapacityResolver.Resolve(
                requiredCountsByModel, modelCapacities, slotPatcher, ams2RootDirectory,
                logWarning: msg => Console.WriteLine($"{msg} (race {raceId})"));

            // Determine the final per-model entry lists: when this class has no registered slot
            // capacities, keep today's exact unbounded behavior. Otherwise, run the 3-pass allocator
            // and mark any redirected/overflow entries so their liveries are forced to solid-colour.
            Dictionary<string, List<(EntryListEntry entry, Ams2TeamEntry team, int driverNumber, bool forceSolidColourFallback)>> finalEntriesByCarModel;

            if (effectiveCapacities == null || effectiveCapacities.Count == 0)
            {
                finalEntriesByCarModel = allItems
                    .GroupBy(i => i.Model)
                    .ToDictionary(
                        g => g.Key,
                        g => g.Select(i => (i.Payload.entry, i.Payload.team, i.Payload.driverNumber, false)).ToList());
            }
            else
            {
                var allocation = SlotCapacityAllocator.Allocate(allItems, effectiveCapacities);

                foreach (var unplaced in allocation.Unplaceable)
                {
                    var (entry, team, driverNumber) = unplaced.Payload;
                    Console.WriteLine($"Warning: no livery slot available anywhere in class '{ams2Class}' for team '{team.TeamId}' driver {driverNumber} (originally car model '{unplaced.Model}'). Skipping livery export for this driver in race {raceId}.");
                }

                finalEntriesByCarModel = new Dictionary<string, List<(EntryListEntry, Ams2TeamEntry, int, bool)>>();
                foreach (var kv in allocation.AssignedByModel)
                {
                    finalEntriesByCarModel[kv.Key] = kv.Value
                        .Select(item => (item.Payload.entry, item.Payload.team, item.Payload.driverNumber, item.Model != kv.Key))
                        .ToList();
                }
            }

            return finalEntriesByCarModel;
        }

        /// <summary>
        /// Resolves the AMS2 car model key + livery slot number a driver will end up with for a
        /// given race, without writing any files - for callers (e.g. the race-launch overlay) that
        /// need to pass these into Ams2RaceConfigurator.ApplyRaceConfigAsync. Mirrors the exact
        /// grouping/numbering <see cref="GenerateLiveryXmlsAMS2"/> uses (both call
        /// <see cref="BuildFinalEntriesByCarModel"/> and number sequentially from
        /// Ams2LiveryConventions.BaseLiveryNumber per car-model group), so the two can never disagree.
        /// Returns null if the driver isn't found in raceEntryList (e.g. no livery slot available).
        /// </summary>
        public (string CarModel, int LiveryNumber)? GetPlayerCarSelection(
            int raceId,
            List<EntryListEntry> raceEntryList,
            string playerDriverId,
            string ams2RootDirectory)
        {
            var finalEntriesByCarModel = BuildFinalEntriesByCarModel(raceId, raceEntryList, ams2RootDirectory);

            foreach (var carModelGroup in finalEntriesByCarModel)
            {
                int currentLiveryNumber = Ams2LiveryConventions.BaseLiveryNumber;
                foreach (var (entry, _, driverNumber, _) in carModelGroup.Value)
                {
                    string driverId = driverNumber == 1 ? entry.Driver1Id : entry.Driver2Id;
                    if (string.IsNullOrEmpty(driverId))
                        continue;

                    if (driverId == playerDriverId)
                        return (carModelGroup.Key, currentLiveryNumber);

                    currentLiveryNumber++;
                }
            }

            return null;
        }

        /// <summary>
        /// Generate livery XML files using AMS2 folder structure by loading and combining individual team XMLs
        /// </summary>
        /// <returns>The car models a livery XML was written for.</returns>
        private IReadOnlyCollection<string> GenerateLiveryXmlsAMS2(
            int raceId,
            List<EntryListEntry> raceEntryList,
            string vehiclesOverridesPath,
            string seasonDirectory,
            string ams2RootDirectory)
        {
            var finalEntriesByCarModel = BuildFinalEntriesByCarModel(raceId, raceEntryList, ams2RootDirectory);

            // Process each car model
            foreach (var carModelGroup in finalEntriesByCarModel)
            {
                string carModel = carModelGroup.Key;
                var entries = carModelGroup.Value;

                var liveryDimensions = TryGetLiveryDimensionsForCarModel(entries, seasonDirectory, raceId);
                int fallbackTextureWidth = liveryDimensions?.width ?? 512;
                int fallbackTextureHeight = liveryDimensions?.height ?? 512;

                // Build paths for this car model
                string carModelDirectory = Path.Combine(vehiclesOverridesPath, carModel);
                string outputXmlPath = Path.Combine(carModelDirectory, $"{carModel}.xml");
                string temporaryTexturesPath = Path.Combine(carModelDirectory, "temporary_textures");

                // Clean up old season files from temporary_textures folder - not in a season export,
                // which writes a fresh folder and must keep every earlier race's textures (the
                // cleanup would take e.g. the "_visor.dds" files, which don't end in "_<year>.dds")
                if (Directory.Exists(temporaryTexturesPath))
                {
                    if (!distinctOverrideTextures)
                        CleanupOldSeasonFiles(temporaryTexturesPath, seasonYear);
                }
                else
                {
                    // Create temporary_textures folder if it doesn't exist
                    Directory.CreateDirectory(temporaryTexturesPath);
                }

                // Create the combined XML document
                XDocument combinedDoc = new XDocument(new XElement("USER_OVERRIDES"));
                XElement rootElement = combinedDoc.Root;

                // Track livery number (must match Ams2LiveryConventions.BaseLiveryNumber, which
                // RcfLiverySlotPatcher also uses as the floor for any new .rcf slot IDs it adds)
                int currentLiveryNumber = Ams2LiveryConventions.BaseLiveryNumber;

                // Generate helmet/visor DDS files for this car model
                GenerateHelmetVisorDDSForCarModel(raceId, carModel, entries, temporaryTexturesPath, seasonDirectory);

                // Drivers whose team has no preview of its own get one made from the helmet
                // just generated, their number and their name.
                var helmetPreviews = GenerateHelmetPreviews(raceId, carModel, entries, temporaryTexturesPath, seasonDirectory);

                // Track preview files already copied for this car model, since LiveryPreview is a
                // team-level field: a 2-driver team would otherwise copy the exact same source file
                // onto the exact same destination twice back-to-back for no reason.
                var copiedPreviewFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // Process each driver slot assigned to this car model
                foreach (var (entry, team, driverNumber, forceSolidColourFallback) in entries)
                {
                    // Get race-specific overrides
                    var raceOverride = team.LiveryOverrides?.FirstOrDefault(o => o.RaceId == raceId);

                    // Get car livery file and driver id for this slot
                    string driverLivery = driverNumber == 1
                        ? (raceOverride?.Driver1Livery ?? team.BaseLiveryDriver1)
                        : (raceOverride?.Driver2Livery ?? team.BaseLiveryDriver2);
                    string driverId = driverNumber == 1 ? entry.Driver1Id : entry.Driver2Id;
                    string previewFile = raceOverride?.LiveryPreview ?? team.LiveryPreview;

                    // Get numbers placements (with race override support)
                    var numbersPlacements = raceOverride?.NumbersPlacements ?? team.NumbersPlacements;

                    // Copy the preview livery file. A team with no preview (baked data with no
                    // season pack) shows the driver's helmet preview, or nothing if none was made.
                    string finalPreviewPath = string.Empty;
                    if (string.IsNullOrEmpty(previewFile))
                    {
                        if (driverId != null && helmetPreviews.TryGetValue((driverId, team.TeamId), out var helmetPreview))
                            finalPreviewPath = helmetPreview;
                    }
                    else if (BakedSeasonMerge.BorrowedFileName(previewFile) is string previewFileName)
                    {
                        // A preview from another season's folder ("../2022/previews/x.dds") would
                        // land outside temporary_textures: it goes in it, named after its whole
                        // path, since several teams' previews may share a file name.
                        finalPreviewPath = Path.Combine("temporary_textures", previewFileName);
                        if (copiedPreviewFiles.Add(previewFile))
                        {
                            CopyAsDDS(previewFile, seasonDirectory, temporaryTexturesPath, previewFileName);
                        }
                    }
                    else
                    {
                        finalPreviewPath = Path.Combine("temporary_textures", previewFile);
                        string finalPreviewPathDirectory = Path.Combine(carModelDirectory, Path.GetDirectoryName(finalPreviewPath));
                        Directory.CreateDirectory(finalPreviewPathDirectory);
                        if (copiedPreviewFiles.Add(previewFile))
                        {
                            CopyAsDDS(previewFile, seasonDirectory, finalPreviewPathDirectory);
                        }
                    }

                    // Process this driver's livery - load individual team XML and append
                    if (!string.IsNullOrEmpty(driverId))
                        ProcessDriverLivery(
                        rootElement,
                        driverId,
                        team,
                        driverLivery,
                        finalPreviewPath,
                        driverNumber,
                        CarNumber(entry, team, driverNumber),
                        currentLiveryNumber++,
                        numbersPlacements,
                        seasonDirectory,
                        carModelDirectory,
                        temporaryTexturesPath,
                        raceId,
                        fallbackTextureWidth,
                        fallbackTextureHeight,
                        carModel,
                        forceSolidColourFallback);
                }

                // Save combined XML
                combinedDoc.Save(outputXmlPath);
                Console.WriteLine($"Generated combined livery XML: {outputXmlPath}");

                // Force garbage collection after processing this car model to release memory
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            // Final garbage collection after all liveries processed
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            return finalEntriesByCarModel.Keys.ToList();
        }

        /// <summary>
        /// Process a single driver's livery: load team XML, apply numbers if needed, update attributes, and append to combined XML
        /// </summary>
        /// <returns>Final livery path (with or without numbers applied)</returns>
        private string ProcessDriverLivery(
            XElement rootElement,
            string driverId,
            Ams2TeamEntry team,
            string liveryFilePath,
            string finalLiveryPreviewPath,
            int driverNumber, // 1 or 2
            int carNumber,
            int liveryNumber,
            IEnumerable<NumbersPlacement> numbersPlacements,
            string seasonDirectory,
            string carModelDirectory,
            string temporaryTexturesPath,
            int raceId,
            int fallbackTextureWidth,
            int fallbackTextureHeight,
            string carModel,
            bool forceSolidColourFallback = false)
        {
            // Get driver data
            if (string.IsNullOrEmpty(driverId) || !driversDict.TryGetValue(driverId, out var driver))
            {
                Console.WriteLine($"Warning: Driver not found: {driverId}");
                return null;
            }

            int driverCarNumber = carNumber;

            // empty unless this is a season export and the team runs an override at this race
            string textureTag = OverrideTextureTag(team, raceId);

            // Path to individual team XML file
            string teamXmlPath = Path.Combine(seasonDirectory, "liveries_xml", $"{team.TeamId}.xml");

            XDocument teamDoc = null;

            // The kit of the car this slot races (for an overflow slot, the sibling model's): its
            // templates paint a team with no season-pack artwork, its livery.xml stands in for a
            // missing team XML.
            var kit = liveryKits?.FindKit(carModel);
            bool usingKitXml = false;

            // A baked team's livery borrowed from another season's pack is painted for the kit's
            // XML: this season's XML of the team (if any, perhaps for another car) is not for it.
            // A path prefixed with the folder's own year (a save's artwork refresh) is not borrowed.
            bool borrowedLivery = team.GenericLivery != null
                && BakedSeasonMerge.OtherSeasonYear(liveryFilePath) is int liverySeason
                && liverySeason.ToString() != Path.GetFileName(seasonDirectory);

            if (borrowedLivery || !File.Exists(teamXmlPath))
            {
                if (!borrowedLivery)
                    Console.WriteLine($"Warning: Team livery XML not found: {teamXmlPath}");
                if (!string.IsNullOrEmpty(team.LiveryXml))
                {
                    // load team xml from savefile
                    teamDoc = XDocument.Parse(team.LiveryXml);
                }
                else if (kit != null && !string.IsNullOrEmpty(kit.LiveryXml) && File.Exists(Path.Combine(kit.Folder, kit.LiveryXml)))
                {
                    teamDoc = XDocument.Load(Path.Combine(kit.Folder, kit.LiveryXml));
                    usingKitXml = true;
                }
                else
                {
                    Console.WriteLine($"Warning: Team livery XML not found in savefile or kit either: {team.TeamId}");
                    return null;
                }
            }
            else
            {
                // Load team XML
                teamDoc = XDocument.Load(teamXmlPath);
            }

            XElement teamRoot = teamDoc.Root;

            if (teamRoot == null || teamRoot.Name != "USER_OVERRIDES")
            {
                Console.WriteLine($"Warning: Invalid team XML structure in {teamXmlPath}");
                return null;
            }

            // A borrowed body was painted against its own season's base livery (Matte, a metallic):
            // the material AMS2 lays under it. On the kit's Default base it can show bare carbon.
            // The merge took it from the source's XML (a baked year's is in its cosmetics); a save
            // from before that falls back to the source pack's XML file.
            string baseLiveryOverride = borrowedLivery && usingKitXml
                ? team.BorrowedBaseLivery ?? BorrowedBaseLivery(seasonDirectory, BakedSeasonMerge.OtherSeasonYear(liveryFilePath).Value, team.TeamId)
                : null;

            // Handle livery file: apply numbers if placements defined, otherwise just copy
            string resolvedLiveryPath = string.IsNullOrEmpty(liveryFilePath)
                ? null
                : (Path.IsPathRooted(liveryFilePath)
                    ? liveryFilePath
                    : Path.Combine(seasonDirectory, liveryFilePath));

            bool hasValidTexture = !forceSolidColourFallback && !string.IsNullOrEmpty(resolvedLiveryPath) && File.Exists(resolvedLiveryPath);

            // Get numbers placements
            string finalLiveryPath;

            // a generic livery's FRESNEL texture (reflective islands), when the team marks any
            string finalFresnelPath = null;

            if (!hasValidTexture)
            {
                string fallbackFilename = $"{team.TeamId}_{driverCarNumber}{textureTag}_{seasonYear}.dds";
                string fallbackPath = Path.Combine(temporaryTexturesPath, fallbackFilename);

                bool generic = team.GenericLivery != null && kit?.Templates?.Count > 0;
                if (generic)
                {
                    // the kit's paint over the base the team chose: what shows through its
                    // see-through islands
                    if (usingKitXml && !string.IsNullOrWhiteSpace(team.GenericLivery.BaseLivery))
                        baseLiveryOverride = team.GenericLivery.BaseLivery;

                    // A template livery in the team's colours, numbers on the template's own
                    // plates; on another kit than the team's own (an overflow slot), that kit's
                    // first template.
                    var template = kit.FindTemplate(team.GenericLivery.Template) ?? kit.Templates[0];
                    GenerateGenericBody(template, kit, team, driverCarNumber, fallbackPath, temporaryTexturesPath);
                    if (GenericFresnelPath(team, fallbackPath) is string fresnelPath)
                        finalFresnelPath = Path.Combine("temporary_textures", Path.GetFileName(fresnelPath));
                }
                else
                {
                    if (team.GenericLivery != null)
                        Console.WriteLine($"Warning: no livery kit for {carModel}: {team.TeamId} races in its solid colour");
                    DdsTextureComposer.GenerateSolidColour(team.Color, fallbackTextureWidth, fallbackTextureHeight, fallbackPath);
                }

                if (!generic && numbersPlacements != null && numbersPlacements.Any())
                {
                    ApplyCarNumbers(
                        fallbackPath,
                        driverCarNumber,
                        numbersPlacements,
                        team.TeamId,
                        seasonYear,
                        seasonDirectory,
                        temporaryTexturesPath,
                        driverNumber,
                        textureTag);
                }

                finalLiveryPath = Path.Combine("temporary_textures", fallbackFilename);
            }
            else if (numbersPlacements != null && numbersPlacements.Any())
            {
                finalLiveryPath = ApplyCarNumbers(
                    liveryFilePath,
                    driverCarNumber,
                    numbersPlacements,
                    team.TeamId,
                    seasonYear,
                    seasonDirectory,
                    temporaryTexturesPath,
                    driverNumber,
                    textureTag);
            }
            else if (BakedSeasonMerge.BorrowedFileName(liveryFilePath) is string borrowedFileName)
            {
                // several borrowed teams' bodies may share a file name (default.dds)
                CopyAsDDS(liveryFilePath, seasonDirectory, carModelDirectory, borrowedFileName);
                finalLiveryPath = borrowedFileName;
            }
            else
            {
                CopyAsDDS(liveryFilePath, seasonDirectory, carModelDirectory);
                finalLiveryPath = Path.GetFileName(liveryFilePath);
            }

            // Process ALL child elements from the team XML
            foreach (var element in teamRoot.Elements())
            {
                // Clone the element
                var clonedElement = new XElement(element);

                // Check element type and update accordingly
                if (element.Name == "LIVERY_OVERRIDE")
                {
                    // Update LIVERY attribute
                    clonedElement.SetAttributeValue("LIVERY", liveryNumber);

                    if (baseLiveryOverride != null)
                        clonedElement.SetAttributeValue("BASELIVERY", baseLiveryOverride);

                    // Update NAME attribute
                    clonedElement.SetAttributeValue("NAME", $"#{driverCarNumber} {team.TeamName} - {driver.Name}");

                    // Update BODY texture PATH if it exists
                    var bodyTexture = clonedElement.Elements("TEXTURE")
                        .FirstOrDefault(t => t.Attribute("NAME")?.Value == "BODY");

                    if (bodyTexture != null && !string.IsNullOrEmpty(finalLiveryPath))
                    {
                        bodyTexture.SetAttributeValue("PATH", finalLiveryPath);
                    }

                    // The kit's XML may name more textures with the body's layout (a model's WINGS):
                    // they take the same file.
                    if (usingKitXml && kit.BodyTextures != null && !string.IsNullOrEmpty(finalLiveryPath))
                    {
                        foreach (var texture in clonedElement.Elements("TEXTURE")
                            .Where(t => kit.BodyTextures.Contains(t.Attribute("NAME")?.Value ?? "", StringComparer.OrdinalIgnoreCase)))
                            texture.SetAttributeValue("PATH", finalLiveryPath);
                    }

                    // where the base's reflection goes: replaces any FRESNEL the XML names
                    if (finalFresnelPath != null)
                    {
                        clonedElement.Elements("TEXTURE").Where(t => t.Attribute("NAME")?.Value == "FRESNEL").Remove();
                        var fresnelTexture = new XElement("TEXTURE", new XAttribute("NAME", "FRESNEL"), new XAttribute("PATH", finalFresnelPath));
                        var bodyElement = clonedElement.Elements("TEXTURE").FirstOrDefault(t => t.Attribute("NAME")?.Value == "BODY");
                        if (bodyElement != null)
                            bodyElement.AddAfterSelf(fresnelTexture);
                        else
                            clonedElement.Add(fresnelTexture);
                    }

                    // Update PREVIEW texture PATH if it exists
                    var previewImageNode = clonedElement.Elements("PREVIEWIMAGE").FirstOrDefault();
                    previewImageNode.SetAttributeValue("PATH", finalLiveryPreviewPath);

                    AddGenericTyres(clonedElement, team, carModelDirectory);
                }
                else if (element.Name == "OUTFIT_OVERRIDE" && usingKitXml)
                {
                    // The kit's outfit has no textures of its own: the team's suit is generated
                    // from the kit's outfit set, or, with nothing to generate it from, the driver
                    // keeps AMS2's default outfit.
                    clonedElement.SetAttributeValue("LIVERY", liveryNumber);
                    if (!FillGeneratedOutfit(clonedElement, kit, team, temporaryTexturesPath))
                        continue;
                }
                else if (element.Name == "HELMET_OVERRIDE")
                {
                    // Update LIVERY attribute
                    clonedElement.SetAttributeValue("LIVERY", liveryNumber);

                    // Update helmet BODY_DIFF texture path if it exists
                    var helmetTexture = clonedElement.Elements("TEXTURE")
                        .FirstOrDefault(t => t.Attribute("NAME")?.Value == "BODY_DIFF");

                    if (helmetTexture != null)
                    {
                        string helmetFilename = $"{driverId}_{team.TeamId}{textureTag}_{seasonYear}.dds";
                        string relativePath = Path.Combine("temporary_textures", helmetFilename);
                        helmetTexture.SetAttributeValue("PATH", relativePath);
                    }

                    // Update visor VISOR_DIFF texture path if it exists
                    var visorTexture = clonedElement.Elements("TEXTURE")
                        .FirstOrDefault(t => t.Attribute("NAME")?.Value == "VISOR_DIFF");

                    if (visorTexture != null)
                    {
                        string visorFilename = $"{driverId}_{team.TeamId}{textureTag}_{seasonYear}_visor.dds";
                        string relativePath = Path.Combine("temporary_textures", visorFilename);
                        visorTexture.SetAttributeValue("PATH", relativePath);
                    }
                }
                else
                {
                    // For any other element type, just update the livery number
                    clonedElement.SetAttributeValue("LIVERY", liveryNumber);
                }


                // Append to combined XML
                rootElement.Add(clonedElement);
            }

            Console.WriteLine($"  Added livery #{liveryNumber}: {driver.Name} ({team.TeamId})");

            return finalLiveryPath;
        }

        /// <summary>
        /// Writes a team's generic livery for one car: the kit template recoloured with the team
        /// palette, the car number drawn on the template's own plates in the team's number style.
        /// Skipped when the file on disk was made from the same inputs.
        /// </summary>
        /// <summary>
        /// Where the FRESNEL texture of a generic livery's body goes (beside it), or null when the
        /// team marks no reflective islands.
        /// </summary>
        private static string GenericFresnelPath(Ams2TeamEntry team, string bodyPath) =>
            team.GenericLivery?.Fresnel?.Count > 0
                ? Path.Combine(Path.GetDirectoryName(bodyPath), Path.GetFileNameWithoutExtension(bodyPath) + "_fresnel.dds")
                : null;

        private void GenerateGenericBody(KitTemplate template, LiveryKit kit, Ams2TeamEntry team, int carNumber, string outputPath, string temporaryTexturesPath)
        {
            var livery = team.GenericLivery;
            string fresnelPath = GenericFresnelPath(team, outputPath);
            string templatePath = Path.Combine(kit.Folder, template.Body);
            var style = liveryKits.FindNumberStyle(livery.NumberStyle);
            string stylePath = liveryKits.NumberStylePath(livery.NumberStyle);
            bool numbers = template.NumbersPlacements?.Count > 0 && style != null && File.Exists(stylePath);
            if (template.NumbersPlacements?.Count > 0 && !numbers)
                Console.WriteLine($"Warning: number style '{livery.NumberStyle}' not found: {team.TeamId} races without numbers");

            string key = string.Join("|", templatePath, File.GetLastWriteTimeUtc(templatePath).Ticks, GenericLiveryComposer.Describe(livery.Palette),
                numbers ? $"{carNumber}|{stylePath}|{livery.NumberFill}|{livery.NumberOutline}|" + string.Join(",", template.NumbersPlacements.Select(p => $"{p.NumberFillKey}/{p.NumberOutlineKey}")) : "no numbers",
                fresnelPath == null ? "no fresnel" : "fresnel=" + string.Join(",", livery.Fresnel.Select(k => k.ToLowerInvariant()).OrderBy(k => k)));
            if (GenericLiveryComposer.IsCached(outputPath, key) && (fresnelPath == null || File.Exists(fresnelPath)))
            {
                Console.WriteLine($"  Generic livery unchanged: {Path.GetFileName(outputPath)}");
                return;
            }

            var body = GenericLiveryComposer.BuildBody(templatePath, livery.Palette);
            var fresnel = fresnelPath == null ? null : GenericLiveryComposer.BuildFresnel(templatePath, livery.Fresnel);
            if (!numbers)
            {
                using (body)
                    DdsTextureComposer.SaveAsDds(body, outputPath);
                if (fresnel != null)
                {
                    using (fresnel)
                        DdsTextureComposer.SaveAsDds(fresnel, fresnelPath);
                }
            }
            else
            {
                var placements = new List<DdsTextureComposer.NumberPlacementData>();
                foreach (var plate in template.NumbersPlacements)
                {
                    int width = plate.SheetSize?.Length == 2 ? plate.SheetSize[0] : 0;
                    int height = plate.SheetSize?.Length == 2 ? plate.SheetSize[1] : 0;
                    // One sheet per team and plate size, shared by its cars (.png: not swept by
                    // the per-season clean-up, and cached on its own inputs).
                    // A plate can name its own digit colours (palette keys); else the team's.
                    string fill = PaletteColour(livery.Palette, plate.NumberFillKey) ?? livery.NumberFill;
                    string outline = PaletteColour(livery.Palette, plate.NumberOutlineKey) ?? livery.NumberOutline;
                    string colours = $"{fill}{outline}".Replace("#", "");
                    string sheetPath = Path.Combine(temporaryTexturesPath, $"{team.TeamId}_numbers_{width}x{height}_{colours}_{seasonYear}.png");
                    string sheetKey = $"{stylePath}|{File.GetLastWriteTimeUtc(stylePath).Ticks}|{fill}|{outline}";
                    if (!GenericLiveryComposer.IsCached(sheetPath, sheetKey))
                    {
                        using var sheet = GenericLiveryComposer.BuildNumberSheet(stylePath, style.TwoColour, width, height, fill, outline);
                        sheet.SaveAsPng(sheetPath);
                        GenericLiveryComposer.MarkCached(sheetPath, sheetKey);
                    }

                    placements.Add(new DdsTextureComposer.NumberPlacementData
                    {
                        NumbersTexture = sheetPath,
                        PlateWidth = plate.NumberPlateWidth,
                        StartX = plate.StartingPoint.X,
                        StartY = plate.StartingPoint.Y,
                        Rotation = plate.EffectiveDegrees,
                        FillColor = plate.FillKey != null ? PaletteColour(livery.Palette, plate.FillKey) : plate.FillColor
                    });
                }
                DdsTextureComposer.ApplyCarNumbers(body, placements, carNumber, temporaryTexturesPath, outputPath, opaqueDigits: true, fresnel, fresnelPath);
            }

            GenericLiveryComposer.MarkCached(outputPath, key);
            Console.WriteLine($"  Generated generic livery ({template.Id}): {Path.GetFileName(outputPath)}");
        }

        /// <summary>
        /// Points a kit OUTFIT_OVERRIDE at suit textures generated from the kit's outfit set in the
        /// team's suit colours (once per team per season, then cached). False when there is
        /// nothing to generate them from: the element is then left out.
        /// </summary>
        private bool FillGeneratedOutfit(XElement outfit, LiveryKit kit, Ams2TeamEntry team, string temporaryTexturesPath)
        {
            var livery = team.GenericLivery;
            var set = livery == null || kit == null ? null : liveryKits.FindOutfitSet(kit.OutfitSet);
            if (set?.Parts == null)
                return false;

            var palette = livery.Suit?.Palette ?? livery.Palette;
            bool any = false;
            foreach (var texture in outfit.Elements("TEXTURE").ToList())
            {
                string name = texture.Attribute("NAME")?.Value;
                if (name == null || !set.Parts.TryGetValue(name, out var part))
                {
                    texture.Remove();
                    continue;
                }

                // A part whose key the suit palette lacks takes the palette's red.
                string colour = part.Key == "harness"
                    ? livery.Suit?.Harness ?? PaletteColour(palette, "red")
                    : PaletteColour(palette, part.Key) ?? PaletteColour(palette, "red");
                colour ??= team.Color;
                string shadingPath = Path.Combine(set.Folder, part.Shading);
                if (string.IsNullOrEmpty(colour) || !File.Exists(shadingPath))
                {
                    texture.Remove();
                    continue;
                }

                string fileName = $"{team.TeamId}_{name.ToLowerInvariant()}_{seasonYear}.dds";
                string outputPath = Path.Combine(temporaryTexturesPath, fileName);
                string key = $"{shadingPath}|{File.GetLastWriteTimeUtc(shadingPath).Ticks}|{colour}";
                if (!GenericLiveryComposer.IsCached(outputPath, key))
                {
                    using var image = GenericLiveryComposer.BuildOutfitPart(shadingPath, TemplateRecolour.ParseColour(colour));
                    DdsTextureComposer.SaveAsDds(image, outputPath);
                    GenericLiveryComposer.MarkCached(outputPath, key);
                }
                texture.SetAttributeValue("PATH", Path.Combine("temporary_textures", fileName));
                any = true;
            }
            return any;
        }

        /// <summary>
        /// Gives a livery the team's tyre set (generic_livery.tyres) unless its XML already names
        /// tyre textures (a season pack's own). The files go once into the shared
        /// Overrides/tyres folder, referenced from the car model folder as ..\tyres\.
        /// </summary>
        private void AddGenericTyres(XElement liveryOverride, Ams2TeamEntry team, string carModelDirectory)
        {
            string setId = team.GenericLivery?.Tyres;
            if (string.IsNullOrEmpty(setId) || liveryKits == null)
                return;
            if (liveryOverride.Elements("TEXTURE").Any(t => (t.Attribute("NAME")?.Value ?? "").StartsWith("TIRE", StringComparison.OrdinalIgnoreCase)))
                return;

            var files = liveryKits.FindTyreSet(setId);
            if (files == null)
            {
                Console.WriteLine($"Warning: tyre set '{setId}' not found: {team.TeamId} keeps its stock tyres");
                return;
            }

            string tyresDirectory = Path.Combine(Path.GetDirectoryName(carModelDirectory), "tyres");
            Directory.CreateDirectory(tyresDirectory);
            foreach (var (textureName, sourcePath) in files)
            {
                if (!File.Exists(sourcePath))
                {
                    Console.WriteLine($"Warning: tyre texture not found: {sourcePath}");
                    continue;
                }
                string fileName = Path.GetFileName(sourcePath);
                string destPath = Path.Combine(tyresDirectory, fileName);
                if (!File.Exists(destPath) || new FileInfo(destPath).Length != new FileInfo(sourcePath).Length)
                    CopyFileOverwrite(sourcePath, destPath);
                liveryOverride.Add(new XElement("TEXTURE",
                    new XAttribute("NAME", textureName),
                    new XAttribute("PATH", Path.Combine("..", "tyres", fileName))));
            }
        }

        /// <summary>
        /// Writes a driver's generic helmet for one helmet model as a PNG beside the race's
        /// textures (once per driver, model and season, then cached) and returns its full path,
        /// or null when the design is missing - the driver then wears the plain default helmet.
        /// </summary>
        private string GenerateGenericHelmet(string driverId, GenericHelmet helmet, HelmetEra era, string outputDirectory)
        {
            string folder = StoragePaths.GenericHelmetDesignsFolder;
            string designFile = GenericHelmetComposer.DesignFile(folder, helmet.Design, era);
            if (!File.Exists(designFile))
            {
                Console.WriteLine($"Warning: generic helmet design '{helmet.Design}' not found for the {era} helmet: {driverId} wears the default one");
                return null;
            }

            string outputPath = Path.Combine(outputDirectory, $"{driverId}_generic_{era}_{seasonYear}.png");
            string overlayFile = GenericHelmetComposer.OverlayFile(folder, era);
            string key = string.Join("|", designFile, File.GetLastWriteTimeUtc(designFile).Ticks,
                File.Exists(overlayFile) ? File.GetLastWriteTimeUtc(overlayFile).Ticks : 0, GenericLiveryComposer.Describe(GenericHelmetComposer.Palette(folder, helmet)));
            if (!GenericLiveryComposer.IsCached(outputPath, key))
            {
                using var image = GenericHelmetComposer.Build(helmet, era, folder);
                image.SaveAsPng(outputPath);
                GenericLiveryComposer.MarkCached(outputPath, key);
                Console.WriteLine($"  Generated generic helmet ({helmet.Design}): {Path.GetFileName(outputPath)}");
            }
            return outputPath;
        }

        /// <summary>
        /// Writes a helmet preview for every slot of this car model whose team (or race
        /// override) names no preview, in parallel; returns the relative path of each, by
        /// (driver, team). Needs this race's helmet textures already written.
        /// </summary>
        private Dictionary<(string driverId, string teamId), string> GenerateHelmetPreviews(
            int raceId,
            string carModel,
            List<(EntryListEntry entry, Ams2TeamEntry team, int driverNumber, bool forceSolidColourFallback)> entries,
            string temporaryTexturesPath,
            string seasonDirectory)
        {
            var maps = HelmetPreviewComposer.LoadMaps(Path.Combine(StoragePaths.HelmetPreviewsFolder, HelmetEraFor(carModel).ToString()));
            if (maps == null)
                return new Dictionary<(string, string), string>();

            var jobs = entries
                .Where(e => string.IsNullOrEmpty(e.team.LiveryOverrides?.FirstOrDefault(o => o.RaceId == raceId)?.LiveryPreview ?? e.team.LiveryPreview))
                .Select(e => (e.team, e.driverNumber, carNumber: CarNumber(e.entry, e.team, e.driverNumber), driverId: e.driverNumber == 1 ? e.entry.Driver1Id : e.entry.Driver2Id))
                .Where(j => !string.IsNullOrEmpty(j.driverId) && driversDict.ContainsKey(j.driverId))
                .ToList();

            var previews = new System.Collections.Concurrent.ConcurrentDictionary<(string, string), string>();
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, job =>
            {
                try
                {
                    string path = GenerateHelmetPreview(job.team, job.driverId, job.driverNumber, job.carNumber, OverrideTextureTag(job.team, raceId), maps, temporaryTexturesPath, seasonDirectory);
                    if (path != null)
                        previews[(job.driverId, job.team.TeamId)] = path;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Warning: helmet preview for {job.driverId} failed: {ex.Message}");
                }
            });
            return new Dictionary<(string, string), string>(previews);
        }

        // The number the car runs at this race: the entry list's, which is the substitute's own
        // when he has one - the custom AI file names the car with it, so the livery must match.
        private static int CarNumber(EntryListEntry entry, Ams2TeamEntry team, int driverNumber)
        {
            int number = driverNumber == 1 ? entry.Driver1Number : entry.Driver2Number;
            if (number > 0)
                return number;
            return driverNumber == 1 ? team.Driver1Contract.DriverNumber : team.Driver2Contract.DriverNumber;
        }

        private string GenerateHelmetPreview(Ams2TeamEntry team, string driverId, int driverNumber, int carNumber, string textureTag,
            HelmetPreviewComposer.HelmetMaps maps, string temporaryTexturesPath, string seasonDirectory)
        {
            string helmetPath = Path.Combine(temporaryTexturesPath, $"{driverId}_{team.TeamId}{textureTag}_{seasonYear}.dds");
            if (!File.Exists(helmetPath))
                return null;

            string background = PaletteColour(team.GenericLivery?.Palette, "red") ?? team.Color ?? "#808080";

            // The number in the team's own style: its generic number style, or its season pack's
            // first number sheet; otherwise lettered.
            string sheetPath = null, sheetKey = "lettered", numberFill = null, numberOutline = null;
            NumberStyle style = null;
            if (team.GenericLivery != null && liveryKits?.FindNumberStyle(team.GenericLivery.NumberStyle) is NumberStyle generic && File.Exists(liveryKits.NumberStylePath(team.GenericLivery.NumberStyle)))
            {
                style = generic;
                sheetPath = liveryKits.NumberStylePath(team.GenericLivery.NumberStyle);
                (numberFill, numberOutline) = NumberColoursFor(team, TemplateRecolour.ParseColour(background));
                sheetKey = $"{sheetPath}|{numberFill}|{numberOutline}";
            }
            else if (team.NumbersPlacements?.FirstOrDefault()?.GetNumbersTexture(driverNumber) is string packSheet)
            {
                string resolved = Path.IsPathRooted(packSheet) ? packSheet : Path.Combine(seasonDirectory, packSheet);
                if (File.Exists(resolved))
                {
                    sheetPath = resolved;
                    sheetKey = $"{resolved}|{File.GetLastWriteTimeUtc(resolved).Ticks}";
                }
            }

            string fileName = $"{driverId}_{team.TeamId}{textureTag}_preview_{seasonYear}.dds";
            string outputPath = Path.Combine(temporaryTexturesPath, fileName);
            // the visor written beside the helmet, when the driver has one
            string visorPath = Path.Combine(temporaryTexturesPath, $"{driverId}_{team.TeamId}{textureTag}_{seasonYear}_visor.dds");
            if (!File.Exists(visorPath))
                visorPath = null;
            string Hash(string path)
            {
                using var md5 = System.Security.Cryptography.MD5.Create();
                using var stream = File.OpenRead(path);
                return Convert.ToHexString(md5.ComputeHash(stream));
            }
            string key = string.Join("|", Hash(helmetPath), visorPath == null ? "no visor" : Hash(visorPath), carNumber, background, sheetKey, maps.Stamp);
            if (!GenericLiveryComposer.IsCached(outputPath, key))
            {
                using var texture = DdsTextureComposer.LoadImage(helmetPath);
                using var visor = visorPath == null ? null : DdsTextureComposer.LoadImage(visorPath);
                using var helmet = HelmetPreviewComposer.RenderHelmet(texture, maps, visor);
                using var sheet = sheetPath == null ? null
                    : style != null ? GenericLiveryComposer.BuildNumberSheet(sheetPath, style.TwoColour, 0, 0, numberFill, numberOutline)
                    : DdsTextureComposer.LoadImage(sheetPath);
                using var card = HelmetPreviewComposer.ComposeCard(helmet, TemplateRecolour.ParseColour(background), carNumber, sheet);
                DdsTextureComposer.SaveAsDds(card, outputPath);
                GenericLiveryComposer.MarkCached(outputPath, key);
                Console.WriteLine($"  Generated helmet preview: {fileName}");
            }
            return Path.Combine("temporary_textures", fileName);
        }

        /// <summary>
        /// The digit colours for the preview's number square: of the team's own number colours and
        /// those of each plate on its template, the pair whose digits stand out most on the square.
        /// </summary>
        private (string fill, string outline) NumberColoursFor(Ams2TeamEntry team, SixLabors.ImageSharp.PixelFormats.Rgba32 square)
        {
            var livery = team.GenericLivery;
            var candidates = new List<(string fill, string outline)> { (livery.NumberFill, livery.NumberOutline) };
            var template = liveryKits?.FindKit(team.Ams2Car)?.FindTemplate(livery.Template);
            foreach (var plate in template?.NumbersPlacements ?? new List<KitNumbersPlacement>())
                candidates.Add((PaletteColour(livery.Palette, plate.NumberFillKey) ?? livery.NumberFill, PaletteColour(livery.Palette, plate.NumberOutlineKey) ?? livery.NumberOutline));

            double Distance(string hex)
            {
                if (string.IsNullOrEmpty(hex)) return 0;
                var c = TemplateRecolour.ParseColour(hex);
                return Math.Sqrt(Math.Pow(c.R - square.R, 2) + Math.Pow(c.G - square.G, 2) + Math.Pow(c.B - square.B, 2));
            }
            return candidates.OrderByDescending(c => Distance(c.fill ?? "#FFFFFF")).First();
        }

        private static string PaletteColour(IReadOnlyDictionary<string, string> palette, string key) =>
            palette?.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

        /// <summary>
        /// Apply car numbers to a livery texture using the NumbersPlacement specifications
        /// </summary>
        /// <returns>The relative path of the livery with numbers applied</returns>
        private string ApplyCarNumbers(
            string baseLiveryPath,
            int carNumber,
            IEnumerable<NumbersPlacement> numbersPlacements,
            string teamId,
            int seasonYear,
            string seasonDirectory,
            string temporaryTexturesPath,
            int driverNumber,
            string textureTag = "")
        {
            // Resolve base livery path
            string resolvedLiveryPath = Path.IsPathRooted(baseLiveryPath)
                ? baseLiveryPath
                : Path.Combine(seasonDirectory, baseLiveryPath);

            if (!File.Exists(resolvedLiveryPath))
            {
                Console.WriteLine($"Warning: Base livery not found for number application: {resolvedLiveryPath}");
                return Path.GetFileName(baseLiveryPath);
            }

            // New naming format: [team_id]_[race_number]_[seasonYear].dds
            string outputFilename = $"{teamId}_{carNumber}{textureTag}_{seasonYear}.dds";
            string outputPath = Path.Combine(temporaryTexturesPath, outputFilename);

            // Build placement data list
            var placements = new List<DdsTextureComposer.NumberPlacementData>();

            foreach (var placement in numbersPlacements)
            {
                placements.Add(new DdsTextureComposer.NumberPlacementData
                {
                    NumbersTexture = placement.GetNumbersTexture(driverNumber),
                    PlateWidth = placement.NumberPlateWidth,
                    StartX = placement.StartingPoint.X,
                    StartY = placement.StartingPoint.Y,
                    Rotation = placement.EffectiveDegrees,
                    FillColor = placement.FillColor
                });
            }

            // Apply all numbers at once
            DdsTextureComposer.ApplyCarNumbers(
                resolvedLiveryPath,
                placements,
                carNumber,
                seasonDirectory,
                outputPath);

            Console.WriteLine($"  Applied car number {carNumber} to livery: {outputFilename}");

            // Return relative path from car model directory
            return Path.Combine("temporary_textures", outputFilename);
        }

        /// <summary>
        /// Generate helmet and visor DDS files for entries using a specific car model
        /// </summary>
        private void GenerateHelmetVisorDDSForCarModel(
            int raceId,
            string carModel,
            List<(EntryListEntry entry, Ams2TeamEntry team, int driverNumber, bool forceSolidColourFallback)> entries,
            string outputDirectory,
            string seasonDirectory)
        {
            foreach (var (entry, team, driverNumber, _) in entries)
            {
                // Get race-specific overrides
                var raceOverride = team.LiveryOverrides?.FirstOrDefault(o => o.RaceId == raceId);

                string driverId = driverNumber == 1 ? entry.Driver1Id : entry.Driver2Id;

                ProcessDriverHelmetVisor(
                    driverId,
                    team,
                    carModel,
                    raceOverride?.HelmetSponsors ?? team.HelmetSponsors,
                    raceOverride?.VisorSponsors ?? team.VisorSponsors,
                    raceOverride?.DriversSpecificHelmet ?? team.DriversSpecificHelmet,
                    outputDirectory,
                    seasonDirectory,
                    OverrideTextureTag(team, raceId));
            }
        }

        /// <summary>
        /// Generate the custom AI XML file
        /// </summary>
        private void GenerateCustomAiXml(
            int raceId,
            List<EntryListEntry> raceEntryList,
            string outputCustomAiXmlPath)
        {
            XDocument doc = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"));
            XElement root = new XElement("custom_ai_drivers");

            foreach (var entry in raceEntryList)
            {
                Ams2TeamEntry team;
                if (!teamsDict.TryGetValue(entry.TeamId, out team)) continue;

                // Add driver 1
                if (!string.IsNullOrEmpty(entry.Driver1Id))
                    AddDriverAiEntry(root, entry.Driver1Id, entry.Driver1Number, team);

                // Add driver 2
                if (!string.IsNullOrEmpty(entry.Driver2Id))
                    AddDriverAiEntry(root, entry.Driver2Id, entry.Driver2Number, team);
            }

            doc.Add(root);
            doc.Save(outputCustomAiXmlPath);
        }

        private void AddDriverAiEntry(XElement root, string driverId, int driverNumber, Ams2TeamEntry team)
        {
            string driverName;
            string nationality;
            Dictionary<string, double> ratings;
            // Use AI driver data with team performance malus
            if (!driversDict.TryGetValue(driverId, out var driver)) return;

            driverName = driver.Name;
            nationality = driver.Nationality;

            // Apply team performance malus to ratings

            if (driver.RatingValues == null)
            {
                // if ratings are NULL it means it's the player, so let's put generic values.
                ratings = new Dictionary<string, double>
                {
                    { "aggression", 0.5 },
                    { "avoidance_of_forced_mistakes", 0.5 },
                    { "avoidance_of_mistakes", 0.5 },
                    { "blue_flag_conceding", 0.5 },
                    { "consistency", 0.5 },
                    { "defending", 0.5 },
                    { "fuel_management", 0.5 },
                    { "qualifying_skill", 0.5 },
                    { "race_skill", 0.5 },
                    { "stamina", 0.5 },
                    { "start_reactions", 0.5 },
                    { "tyre_management", 0.5 },
                    { "weather_tyre_changes", 0.5 },
                    { "wet_skill", 0.5 }
                };
            }
            else
            {
                ratings = new Dictionary<string, double>(driver.RatingValues);
                //remove vehicle-specific scalars and vehicle_reliability as it's purely set up via the team performance malus
                foreach (var key in Ams2AiRatingLimits.CarKeys)
                {
                    ratings.Remove(key);
                }
            }

            // Apply team performance malus if exists (driver-2-specific car malus if defined)
            var carPerformanceMalus = team.GetAms2CarPerformanceMalus(driverNumber);
            foreach (var (ratingName, malus) in carPerformanceMalus)
            {
                // a scalar malus of 0 is a field left unset (the team editor's default), not a scalar of 0
                if (Ams2AiRatingLimits.IsScalar(ratingName) && malus == 0) continue;

                double baseValue = ratings.TryGetValue(ratingName, out var currentValue) ? currentValue : 0;
                ratings[ratingName] = Math.Max(0.0, baseValue - malus);
            }

            // Apply the team's improvement packages on top of the malus-adjusted values, so the
            // upgraded value becomes the car's new baseline. A scalar the team doesn't otherwise
            // export starts from the neutral 1.0.
            if (team.ImprovementPackages != null)
            {
                foreach (var packageValue in team.ImprovementPackages.Where(p => p.Values != null).SelectMany(p => p.Values))
                {
                    double baseValue = ratings.TryGetValue(packageValue.Key, out var currentValue) ? currentValue : 1.0;
                    ratings[packageValue.Key] = baseValue + packageValue.Value;
                }
            }

            // add variation to the driver's ratings to avoid AI drivers being too similar; the car's
            // values are left alone so both cars of a team (and the player's) stay the car the season
            // pack calibrated
            if (aiRatingsVariation)
            {
                foreach (var ratingKey in ratings.Keys.Except(Ams2AiRatingLimits.CarKeys).ToList())
                {
                    var variation = Random.Shared.Next(-50, 51) / 1000.0; // -5% to +5% variation
                    ratings[ratingKey] += Math.Round(variation, 3);
                }
            }

            // clamp everything to the range AMS2 accepts - out of range, the game ignores the value
            foreach (var ratingKey in ratings.Keys.ToList())
            {
                double clamped = Ams2AiRatingLimits.Clamp(ratingKey, ratings[ratingKey]);
                if (clamped != ratings[ratingKey])
                    Console.WriteLine($"  {driverName}: {ratingKey} {ratings[ratingKey]:0.###} clamped to {clamped:0.###}");
                ratings[ratingKey] = clamped;
            }

            
            // Create driver element
            string liveryName = $"#{driverNumber} {team.TeamName} - {driverName}";
            XElement driverElement = new XElement("driver",
                new XAttribute("livery_name", liveryName)
            );

            // Add ratings
            foreach (var ratingKvp in ratings.OrderBy(kvp => kvp.Key))
            {
                driverElement.Add(new XElement(ratingKvp.Key, ratingKvp.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
            }

            // Add driver name
            driverElement.Add(new XElement("name", driverName));

            // Add country
            driverElement.Add(new XElement("country", nationality));

            root.Add(driverElement);
        }

        private (int width, int height)? TryGetLiveryDimensionsForCarModel(List<(EntryListEntry entry, Ams2TeamEntry team, int driverNumber, bool forceSolidColourFallback)> entries, string seasonDirectory, int raceId)
        {
            foreach (var (entry, team, driverNumber, _) in entries)
            {
                var raceOverride = team.LiveryOverrides?.FirstOrDefault(o => o.RaceId == raceId);

                string liveryPath = driverNumber == 1
                    ? (raceOverride?.Driver1Livery ?? team.BaseLiveryDriver1)
                    : (raceOverride?.Driver2Livery ?? team.BaseLiveryDriver2);

                if (string.IsNullOrEmpty(liveryPath)) continue;

                string resolved = Path.IsPathRooted(liveryPath)
                    ? liveryPath
                    : Path.Combine(seasonDirectory, liveryPath);

                if (!File.Exists(resolved)) continue;

                try
                {
                    var info = Image.Identify(resolved);
                    return (info.Width, info.Height);
                }
                catch { continue; }
            }

            return null;
        }
    }
}