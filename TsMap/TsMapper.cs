using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TsMap.Common;
using TsMap.FileSystem;
using TsMap.Helpers;
using TsMap.Helpers.Logger;
using TsMap.Map.Overlays;
using TsMap.TsItem;
using System.Web.Script.Serialization;
using TsMap.Utils;

namespace TsMap
{
    public class TsMapper
    {
        private readonly string _gameDir;
        private List<Mod> _mods;

        public bool IsEts2 = true;

        private List<string> _sectorFiles;

        internal MapOverlayManager OverlayManager { get; private set; }
        public LocalizationManager Localization { get; private set; }

        private readonly Dictionary<ulong, TsPrefab> _prefabLookup = new Dictionary<ulong, TsPrefab>();
        private readonly Dictionary<ulong, TsCity> _citiesLookup = new Dictionary<ulong, TsCity>();
        private readonly Dictionary<ulong, TsCountry> _countriesLookup = new Dictionary<ulong, TsCountry>();
        private readonly Dictionary<ulong, TsRoadLook> _roadLookup = new Dictionary<ulong, TsRoadLook>();
        private readonly List<TsFerryConnection> _ferryConnectionLookup = new List<TsFerryConnection>();

        public readonly List<TsRoadItem> Roads = new List<TsRoadItem>();
        public readonly List<TsRoadItem> HiddenRoads = new List<TsRoadItem>();
        public readonly List<TsPrefabItem> Prefabs = new List<TsPrefabItem>();
        public readonly List<TsPrefabItem> HiddenPrefabs = new List<TsPrefabItem>();
        public readonly List<TsMapAreaItem> MapAreas = new List<TsMapAreaItem>();
        public readonly List<TsCityItem> Cities = new List<TsCityItem>();
        public readonly List<TsFerryItem> FerryConnections = new List<TsFerryItem>();
        public readonly List<TsCompanyItem> Companies = new List<TsCompanyItem>();
        public readonly List<TsTriggerItem> Triggers = new List<TsTriggerItem>();
        public readonly List<TsCutsceneItem> Viewpoints = new List<TsCutsceneItem>();
        public readonly List<TsBusStopItem> BusStops = new List<TsBusStopItem>();
        public readonly List<TsBuildingItem> Buildings = new List<TsBuildingItem>();
        public readonly List<TsModelItem> Models = new List<TsModelItem>();
        private readonly Dictionary<ulong, TsModelDescription> _modelDescriptions = new Dictionary<ulong, TsModelDescription>();
        private readonly Dictionary<ulong, string> _modelPmgPaths = new Dictionary<ulong, string>();
        public readonly List<TsCargoDef> CargoDefs = new List<TsCargoDef>();
        public readonly List<TsCarCargoDef> CarCargoDefs = new List<TsCarCargoDef>();
        public readonly List<TsCarJobDef> CarJobDefs = new List<TsCarJobDef>();
        public readonly List<TsCompanyDef> CompanyDefs = new List<TsCompanyDef>();
        public readonly List<TsServiceDef> Services = new List<TsServiceDef>();

        public readonly Dictionary<ulong, TsNode> Nodes = new Dictionary<ulong, TsNode>();

        // All map items by UID — O(1) ForwardItem/BackwardItem resolution
        public readonly Dictionary<ulong, TsItem.TsItem> Items = new Dictionary<ulong, TsItem.TsItem>();

        public float minX = float.MaxValue;
        public float maxX = float.MinValue;
        public float minZ = float.MaxValue;
        public float maxZ = float.MinValue;

        private List<TsSector> Sectors { get; set; }

        internal readonly List<TsItem.TsItem> MapItems = new List<TsItem.TsItem>();

        /// <summary>
        /// When non-null, only map databases whose name (without extension) appears in this list
        /// will be loaded. Set before calling <see cref="Parse"/>.
        /// Example: <c>new List&lt;string&gt; { "europe" }</c>
        /// </summary>
        public IEnumerable<TsCountry> Countries => _countriesLookup.Values;

        public IReadOnlyList<string> MapFilter { get; set; } = null;

        public TsMapper(string gameDir, List<Mod> mods)
        {
            _gameDir = gameDir;
            _mods = mods;
            Sectors = new List<TsSector>();

            OverlayManager = new MapOverlayManager();
            Localization = new LocalizationManager();
        }

        public List<DlcGuard> GetDlcGuardsForCurrentGame()
        {
            return IsEts2
                ? Consts.DefaultEts2DlcGuards
                : Consts.DefaultAtsDlcGuards;
        }

        private void ParseCityFiles()
        {
            var defDirectory = UberFileSystem.Instance.GetDirectory("def");
            if (defDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def' dir");
                return;
            }

            foreach (var cityFileName in defDirectory.GetFiles("city"))
            {
                var cityFile = UberFileSystem.Instance.GetFile($"def/{cityFileName}");

                var data = cityFile.Entry.Read();
                var lines = Encoding.UTF8.GetString(data).Split('\n');
                foreach (var line in lines)
                {
                    if (line.TrimStart().StartsWith("#")) continue;
                    if (line.Contains("@include"))
                    {
                        var path = PathHelper.GetFilePath(line.Split('"')[1], "def");
                        var city = new TsCity(path);
                        if (city.Token != 0 && !_citiesLookup.ContainsKey(city.Token))
                        {
                            _citiesLookup.Add(city.Token, city);
                        }
                    }
                }
            }
        }

        private void ParseCountryFiles()
        {
            var defDirectory = UberFileSystem.Instance.GetDirectory("def");
            if (defDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def' dir");
                return;
            }

            foreach (var countryFilePath in defDirectory.GetFiles("country"))
            {
                var countryFile = UberFileSystem.Instance.GetFile($"def/{countryFilePath}");

                var data = countryFile.Entry.Read();
                var lines = Encoding.UTF8.GetString(data).Split('\n');
                foreach (var line in lines)
                {
                    if (line.TrimStart().StartsWith("#")) continue;
                    if (line.Contains("@include"))
                    {
                        var path = PathHelper.GetFilePath(line.Split('"')[1], "def");
                        var country = new TsCountry(path);
                        if (country.Token != 0 && !_countriesLookup.ContainsKey(country.Token))
                        {
                            _countriesLookup.Add(country.Token, country);
                        }
                    }
                }
            }
        }

        private void ParsePrefabFiles()
        {
            var worldDirectory = UberFileSystem.Instance.GetDirectory("def/world");
            if (worldDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def/world' dir");
                return;
            }

            foreach (var prefabFileName in worldDirectory.GetFiles("prefab"))
            {
                if (!prefabFileName.StartsWith("prefab")) continue;
                var prefabFile = UberFileSystem.Instance.GetFile($"def/world/{prefabFileName}");

                var data = prefabFile.Entry.Read();
                var lines = Encoding.UTF8.GetString(data).Split('\n');

                var token = 0UL;
                var path = "";
                var category = "";
                foreach (var line in lines)
                {
                    var (validLine, key, value) = SiiHelper.ParseLine(line);
                    if (validLine)
                    {
                        if (key == "prefab_model")
                        {
                            token = ScsToken.StringToToken(SiiHelper.Trim(value.Split('.')[1]));
                        }
                        else if (key == "prefab_desc")
                        {
                            path = PathHelper.EnsureLocalPath(value.Split('"')[1]);
                        }
                        else if (key == "category")
                        {
                            category = value.Contains('"') ? value.Split('"')[1] : value.Trim();
                        }
                    }

                    if (line.Contains("}") && token != 0 && path != "")
                    {
                        try
                        {
                            var prefab = new TsPrefab(path, token, category);
                            if (prefab.Token != 0 && !_prefabLookup.ContainsKey(prefab.Token))
                            {
                                _prefabLookup.Add(prefab.Token, prefab);
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Instance.Error($"Failed to load Prefab '{path}': {ex.Message}");
                        }
                        finally
                        {
                            token = 0;
                            path = "";
                            category = "";
                        }
                    }
                }
            }
        }

        private void ParseRoadLookFiles()
        {
            var worldDirectory = UberFileSystem.Instance.GetDirectory("def/world");
            if (worldDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def/world' dir");
                return;
            }

            foreach (var roadLookFileName in worldDirectory.GetFiles("road_look"))
            {
                if (!roadLookFileName.StartsWith("road")) continue;
                var roadLookFile = UberFileSystem.Instance.GetFile($"def/world/{roadLookFileName}");

                var data = roadLookFile.Entry.Read();
                var lines = Encoding.UTF8.GetString(data).Split('\n');
                TsRoadLook roadLook = null;

                foreach (var line in lines)
                {
                    var (validLine, key, value) = SiiHelper.ParseLine(line);
                    if (validLine)
                    {
                        if (key == "road_look")
                        {
                            roadLook = new TsRoadLook(ScsToken.StringToToken(SiiHelper.Trim(value.Split('.')[1].Trim('{'))));
                        }
                        if (roadLook == null) continue;
                        if (key == "lanes_left[]")
                        {
                            roadLook.LanesLeft.Add(value);
                        }
                        else if (key == "lanes_right[]")
                        {
                            roadLook.LanesRight.Add(value);
                        }
                        else if (key == "road_offset")
                        {
                            roadLook.Offset = float.Parse(value, CultureInfo.InvariantCulture);
                        }
                    }

                    if (line.Contains("}") && roadLook != null)
                    {
                        if (roadLook.Token != 0 && !_roadLookup.ContainsKey(roadLook.Token))
                        {
                            _roadLookup.Add(roadLook.Token, roadLook);
                            roadLook = null;
                        }
                    }
                }
            }
        }

        public TsModelDescription GetModelDescription(ulong token)
        {
            return _modelDescriptions.TryGetValue(token, out var desc) ? desc : null;
        }

        /// <summary>Phase 1: builds token→pmgPath index from def/world/model*.sii (no .pmg loading).</summary>
        private void ParseModelFiles()
        {
            var worldDirectory = UberFileSystem.Instance.GetDirectory("def/world");
            if (worldDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def/world' dir for model files");
                return;
            }

            foreach (var modelFileName in worldDirectory.GetFiles("model"))
            {
                if (!modelFileName.StartsWith("model")) continue;
                var modelFile = UberFileSystem.Instance.GetFile($"def/world/{modelFileName}");
                if (modelFile == null) continue;

                var data = modelFile.Entry.Read();
                var lines = Encoding.UTF8.GetString(data).Split('\n');

                var token = 0UL;
                var path = "";

                foreach (var line in lines)
                {
                    var (validLine, key, value) = SiiHelper.ParseLine(line);
                    if (validLine)
                    {
                        if (key == "model_def")
                        {
                            var parts = value.Split('.');
                            if (parts.Length >= 2)
                                token = ScsToken.StringToToken(SiiHelper.Trim(parts[1]));
                        }
                        else if (key == "model_desc")
                        {
                            path = value.Contains('"') ? value.Split('"')[1] : SiiHelper.Trim(value);
                            path = PathHelper.EnsureLocalPath(path);
                        }
                    }

                    if (line.Contains("}") && token != 0 && path != "")
                    {
                        try
                        {
                            var isBuilding = path.Contains("/building/");
                            var isPanoramaBuilding = path.Contains("/panorama/") && path.Contains("building");
                            if ((isBuilding || isPanoramaBuilding) && path.EndsWith(".pmd") && !_modelPmgPaths.ContainsKey(token))
                                _modelPmgPaths.Add(token, path.Substring(0, path.Length - 4) + ".pmg");
                        }
                        finally
                        {
                            token = 0;
                            path = "";
                        }
                    }
                }
            }
        }

        /// <summary>Phase 2: loads .pmg headers only for model tokens actually present in the map.</summary>
        private void LoadModelDescriptions()
        {
            var neededTokens = new HashSet<ulong>(Models.Select(m => m.ModelToken));
            foreach (var token in neededTokens)
            {
                if (!_modelPmgPaths.TryGetValue(token, out var pmgPath)) continue;
                var pmgFile = UberFileSystem.Instance.GetFile(pmgPath);
                if (pmgFile == null) continue;
                var desc = TsModelDescription.ParsePmgHeader(pmgFile.Entry.Read());
                if (desc != null)
                    _modelDescriptions[token] = desc;
            }
        }

        private void ParseFerryConnections()
        {
            var connectionDirectory = UberFileSystem.Instance.GetDirectory("def/ferry/connection");
            if (connectionDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def/ferry/connection' dir");
                return;
            }

            foreach (var ferryConnectionFilePath in connectionDirectory.GetFilesByExtension("def/ferry/connection", ".sui", ".sii"))
            {
                var ferryConnectionFile = UberFileSystem.Instance.GetFile(ferryConnectionFilePath);

                var data = ferryConnectionFile.Entry.Read();
                var lines = Encoding.UTF8.GetString(data).Split('\n');

                TsFerryConnection conn = null;

                foreach (var line in lines)
                {
                    var (validLine, key, value) = SiiHelper.ParseLine(line);
                    if (validLine)
                    {
                        if (conn != null)
                        {
                            if (key == "price")
                            {
                                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var price))
                                    conn.Price = (int)price;
                            }
                            else if (key == "time")
                            {
                                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var time))
                                    conn.TimeMinutes = (int)time;
                            }
                            else if (key == "distance")
                            {
                                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var distance))
                                    conn.DistanceKm = (int)distance;
                            }
                            else if (key.Contains("connection_positions"))
                            {
                                var index = int.Parse(key.Split('[')[1].Split(']')[0]);
                                var vector = value.Split('(')[1].Split(')')[0];
                                var values = vector.Split(',');
                                var x = float.Parse(values[0], CultureInfo.InvariantCulture);
                                var z = float.Parse(values[2], CultureInfo.InvariantCulture);
                                conn.AddConnectionPosition(index, x, z);
                            }
                            else if (key.Contains("connection_directions"))
                            {
                                var index = int.Parse(key.Split('[')[1].Split(']')[0]);
                                var vector = value.Split('(')[1].Split(')')[0];
                                var values = vector.Split(',');
                                var x = float.Parse(values[0], CultureInfo.InvariantCulture);
                                var z = float.Parse(values[2], CultureInfo.InvariantCulture);
                                conn.AddRotation(index, Math.Atan2(z, x));
                            }
                        }

                        if (key == "ferry_connection")
                        {
                            var portIds = value.Split('.');
                            conn = new TsFerryConnection
                            {
                                StartPortToken = ScsToken.StringToToken(portIds[1]),
                                EndPortToken = ScsToken.StringToToken(portIds[2].TrimEnd('{').Trim())
                            };
                        }
                    }

                    if (!line.Contains("}") || conn == null) continue;

                    var existingItem = _ferryConnectionLookup.FirstOrDefault(item =>
                        (item.StartPortToken == conn.StartPortToken && item.EndPortToken == conn.EndPortToken) ||
                        (item.StartPortToken == conn.EndPortToken && item.EndPortToken == conn.StartPortToken)); // Check if connection already exists
                    if (existingItem == null) _ferryConnectionLookup.Add(conn);
                    conn = null;
                }
            }
        }

        /// <summary>
        /// Parse all definition files
        /// </summary>
        private void ParseDefFiles()
        {
            var startTime = DateTime.Now.Ticks;
            ParseCityFiles();
            Logger.Instance.Info($"Loaded {_citiesLookup.Count} cities in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");

            startTime = DateTime.Now.Ticks;
            ParseCountryFiles();
            Logger.Instance.Info($"Loaded {_countriesLookup.Count} countries in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");

            startTime = DateTime.Now.Ticks;
            ParsePrefabFiles();
            Logger.Instance.Info($"Loaded {_prefabLookup.Count} prefabs in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");

            startTime = DateTime.Now.Ticks;
            ParseRoadLookFiles();
            Logger.Instance.Info($"Loaded {_roadLookup.Count} roads in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");

            startTime = DateTime.Now.Ticks;
            ParseFerryConnections();
            Logger.Instance.Info($"Loaded {_ferryConnectionLookup.Count} ferry connections in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");

            startTime = DateTime.Now.Ticks;
            ParseModelFiles();
            Logger.Instance.Info($"Indexed {_modelPmgPaths.Count} model pmg paths in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");
        }

        /// <summary>
        /// Parse all .base files
        /// </summary>
        private void LoadSectorFiles()
        {
            var baseMapEntry = UberFileSystem.Instance.GetDirectory("map");
            if (baseMapEntry == null)
            {
                Logger.Instance.Error("Could not read 'map' dir");
                return;
            }

            var mbdFilePaths = baseMapEntry.GetFilesByExtension("map", ".mbd"); // Get the map names from the mbd files
            if (mbdFilePaths.Count == 0)
            {
                Logger.Instance.Error("Could not find mbd file");
                return;
            }

            _sectorFiles = new List<string>();
            var hasGameMap = false;

            var matchedFilterNames = MapFilter != null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;

            foreach (var filePath in mbdFilePaths)
            {
                var mapName = PathHelper.GetFileNameWithoutExtensionFromPath(filePath);

                if (MapFilter != null && !MapFilter.Any(f => string.Equals(f, mapName, StringComparison.OrdinalIgnoreCase)))
                {
                    Logger.Instance.Info($"Skipping map database '{mapName}' (not in --mdb filter)");
                    continue;
                }

                matchedFilterNames?.Add(mapName);
                IsEts2 = !(mapName == "usa");
                if (mapName == "europe" || mapName == "usa") hasGameMap = true;

                var mapFileDir = UberFileSystem.Instance.GetDirectory($"map/{mapName}");
                if (mapFileDir == null)
                {
                    Logger.Instance.Error($"Could not read 'map/{mapName}' directory");
                    return;
                }

                _sectorFiles.AddRange(mapFileDir.GetFilesByExtension($"map/{mapName}", ".base"));
                _sectorFiles.AddRange(mapFileDir.GetFilesByExtension($"map/{mapName}", ".aux"));
            }

            if (hasGameMap)
            {
                var eventMapDir = UberFileSystem.Instance.GetDirectory("map/event2023");
                if (eventMapDir != null)
                {
                    var eventSectors = eventMapDir.GetFilesByExtension("map/event2023", ".base", ".aux");
                    if (eventSectors.Count > 0)
                    {
                        _sectorFiles.AddRange(eventSectors);
                        Logger.Instance.Info($"Loaded {eventSectors.Count} temporary event map sectors");
                    }
                }
            }

            if (MapFilter != null)
            {
                foreach (var requested in MapFilter)
                {
                    if (!matchedFilterNames.Contains(requested))
                        Logger.Instance.Warning($"Map database '{requested}' requested via --mdb filter was not found");
                }
            }
        }

        /// <summary>
        /// Parse through all .scs files and retrieve all necessary files
        /// </summary>
        public void Parse()
        {
            var startTime = DateTime.Now.Ticks;

            if (!Directory.Exists(_gameDir))
            {
                Logger.Instance.Error("Could not find Game directory.");
                return;
            }

            UberFileSystem.Instance.AddSourceDirectory(_gameDir);

            _mods.Reverse(); // Highest priority mods (top) need to be loaded last

            foreach (var mod in _mods)
            {
                if (mod.Load) UberFileSystem.Instance.AddSourceFile(mod.ModPath);
            }

            var customResourcesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "custom_resources.zip");
            if (File.Exists(customResourcesPath))
            {
                UberFileSystem.Instance.AddSourceFile(customResourcesPath);
            }
            else
            {
                Logger.Instance.Warning($"custom_resources.zip not found at {customResourcesPath}");
            }

            Logger.Instance.Info($"Loaded all .scs files in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");

            ParseDefFiles();
            LoadSectorFiles();

            var preLocaleTime = DateTime.Now.Ticks;
            Localization.LoadLocaleValues();
            Logger.Instance.Info($"It took {(DateTime.Now.Ticks - preLocaleTime) / TimeSpan.TicksPerMillisecond} ms to read all locale files");

            if (_sectorFiles == null) return;
            var preMapParseTime = DateTime.Now.Ticks;
            Sectors = _sectorFiles.Select(file => new TsSector(this, file)).ToList();
            Sectors.ForEach(sec => sec.Parse());
            Sectors.ForEach(sec => sec.ClearFileData());
            Logger.Instance.Info($"It took {(DateTime.Now.Ticks - preMapParseTime) / TimeSpan.TicksPerMillisecond} ms to parse all (*.base) files");

            startTime = DateTime.Now.Ticks;
            LoadModelDescriptions();
            Logger.Instance.Info($"Loaded {_modelDescriptions.Count} model descriptions for {Models.Count} map models in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");

            // Populate Items dict then SetForwardBackward
            foreach (var item in MapItems) Items[item.Uid] = item;
            foreach (var node in Nodes)
            {
                if (Items.TryGetValue(node.Value.ForwardItemUID,  out var fwd)) node.Value.ForwardItem  = fwd;
                if (Items.TryGetValue(node.Value.BackwardItemUID, out var bwd)) node.Value.BackwardItem = bwd;
            }

            foreach (var mapItem in MapItems)
            {
                mapItem.Update();
            }

            var invalidFerryConnections = _ferryConnectionLookup.Where(x => x.StartPortLocation == PointF.Empty || x.EndPortLocation == PointF.Empty).ToList();
            foreach (var invalidFerryConnection in invalidFerryConnections)
            {
                _ferryConnectionLookup.Remove(invalidFerryConnection);
                Logger.Instance.Debug($"Ignored ferry connection " +
                    $"'{ScsToken.TokenToString(invalidFerryConnection.StartPortToken)}-{ScsToken.TokenToString(invalidFerryConnection.EndPortToken)}' " +
                    $"due to not having Start/End location set.");
            }

            this.ParseCargoFiles();
            this.ParseCarCargoFiles();
            this.ParseCompanyFiles();

            Logger.Instance.Info($"Loaded {OverlayManager.GetOverlayImagesCount()} overlay images, with {OverlayManager.GetOverlays().Count} overlays on the map");
            Logger.Instance.Info($"It took {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond} ms to fully load.");
        }

        public void ExportInfo(string exportPath)
        {
            //if (exportFlags.IsActive(ExportFlags.CityList))
            ExportCities(exportPath);
            //if (exportFlags.IsActive(ExportFlags.CountryList)) 
            ExportCountries(exportPath);
            //if (exportFlags.IsActive(ExportFlags.OverlayList)) 
            ExportOverlays(exportPath);
            ExportBusStops(exportPath);
            ExportCargoDefs(exportPath);
            ExportCarCargoDefs(exportPath);
            ExportCarJobDefs(exportPath);
            ExportServices(exportPath);
            ExportCompanyDefs(exportPath);
            //ExportRoads(exportPath); // Add roads export for 3D viewer
            //ExportPrefabs(exportPath); // Add prefabs export for 3D viewer
            //ExportBuildings(exportPath); // Add buildings export for 3D viewer
        }

        /// <summary>
        /// Creates a json file with the positions and names (w/ localizations) of all cities
        /// </summary>
        public void ExportCities(string path)
        {
            if (!Directory.Exists(path)) return;

            var companyDefByInGameId = CompanyDefs
                .Where(d => d.InGameId != null)
                .GroupBy(d => d.InGameId.Split('.').Last())
                .ToDictionary(g => g.Key, g => g.First());

            var citiesJArr = new JArray();
            foreach (var city in Cities)
            {
                if (city.Hidden) continue;
                var cityJObj = JObject.FromObject(city.City);
                cityJObj["X"] = city.X;
                cityJObj["Y"] = city.Z;
                cityJObj["InGameId"] = ScsToken.TokenToString(city.City.Token);
                cityJObj["LocalizationToken"] = city.City.LocalizationToken;

                var companiesJArr = new JArray();
                foreach (var company in Companies)
                {
                    if (company.Hidden || company.City == null) continue;
                    if (company.City.Token != city.City.Token) continue;

                    companyDefByInGameId.TryGetValue(company.CompanyDefId, out var def);
                    companiesJArr.Add(new JObject
                    {
                        ["id"] = company.CompanyDefId,
                        ["name"] = def?.Name ?? company.CompanyDefId
                    });
                }
                cityJObj["Companies"] = companiesJArr;

                if (_countriesLookup.ContainsKey(ScsToken.StringToToken(city.City.Country)))
                {
                    var country = _countriesLookup[ScsToken.StringToToken(city.City.Country)];
                    cityJObj["CountryId"] = country.CountryId;
                }
                else
                {
                    Logger.Instance.Warning($"Could not find country for {city.City.Name}");
                }

                //if (exportFlags.IsActive(ExportFlags.CityLocalizedNames))
                //{
                    cityJObj["LocalizedNames"] = new JObject();
                    foreach (var locale in Localization.GetLocales())
                    {
                        var locCityName = Localization.GetLocaleValue(city.City.LocalizationToken, locale);
                        if (locCityName != null)
                        {
                            cityJObj["LocalizedNames"][locale] = locCityName;
                        }
                    }
                //}

                citiesJArr.Add(cityJObj);
            }
            File.WriteAllText(Path.Combine(path, "Cities.json"), citiesJArr.ToString(Formatting.Indented));
        }
        /// <summary>
        /// Creates a json file with the positions and names (w/ localizations) of all countries
        /// </summary>
        public void ExportCountries(string path)
        {
            if (!Directory.Exists(path)) return;
            var countriesJArr = new JArray();
            foreach (var country in _countriesLookup.Values)
            {
                var countryJObj = JObject.FromObject(country);
                countryJObj["LocalizationToken"] = country.LocalizationToken;

                //if (exportFlags.IsActive(ExportFlags.CountryLocalizedNames))
                //{
                    countryJObj["LocalizedNames"] = new JObject();
                    foreach (var locale in Localization.GetLocales())
                    {
                        var locCountryName = Localization.GetLocaleValue(country.LocalizationToken, locale);
                        if (locCountryName != null)
                        {
                            countryJObj["LocalizedNames"][locale] = locCountryName;
                        }
                    }
                //}
                countriesJArr.Add(countryJObj);
            }
            File.WriteAllText(Path.Combine(path, "Countries.json"), countriesJArr.ToString(Formatting.Indented));
        }

        /// <summary>
        /// Saves all overlays as .png images.
        /// Creates a json file with all positions of said overlays
        /// </summary>
        /// <remarks>
        /// ZoomLevelVisibility flags: Multiple can be selected at the same time,
        /// eg. if value is 3 then 0 and 1 are both selected
        /// Selected = hidden (0-7 => numbers in game editor)
        /// 1 = (Nav map, 3D view, zoom 0) (0)
        /// 2 = (Nav map, 3D view, zoom 1) (1)
        /// 4 = (Nav map, 2D view, zoom 0) (2)
        /// 8 = (Nav map, 2D view, zoom 1) (3)
        /// 16 = (World map, zoom 0) (4)
        /// 32 = (World map, zoom 1) (5)
        /// 64 = (World map, zoom 2) (6)
        /// 128 = (World map, zoom 3) (7)
        /// </remarks>
        /// <param name="path"></param>
        public void ExportOverlays(string path)
        {
            if (!Directory.Exists(path)) return;

            var saveAsPNG = true; // exportFlags.IsActive(ExportFlags.OverlayPNGs);

            var overlayPath = Path.Combine(path, "Overlays");
            if (saveAsPNG) Directory.CreateDirectory(overlayPath);

            var overlaysJArr = new JArray();
            foreach (var mapOverlay in OverlayManager.GetOverlays())
            {
                var b = mapOverlay.GetBitmap();
                if (b == null) continue;

                var overlayJObj = new JObject
                {
                    ["X"] = mapOverlay.Position.X,
                    ["Y"] = mapOverlay.Position.Y,
                    ["Name"] = mapOverlay.OverlayName,
                    ["Type"] = mapOverlay.TypeName,
                    ["Width"] = b.Width,
                    ["Height"] = b.Height,
                    ["DlcGuard"] = mapOverlay.DlcGuard,
                    ["IsSecret"] = mapOverlay.IsSecret,
                    ["City"] = FindCityInGameId(mapOverlay.Position.X, mapOverlay.Position.Y)
                };

                if (mapOverlay.ZoomLevelVisibility != 0)
                    overlayJObj["ZoomLevelVisibility"] = mapOverlay.ZoomLevelVisibility;

                overlaysJArr.Add(overlayJObj);
                if (saveAsPNG && !File.Exists(Path.Combine(overlayPath, $"{mapOverlay.OverlayName}.png")))
                    b.Save(Path.Combine(overlayPath, $"{mapOverlay.OverlayName}.png"));
            }

            File.WriteAllText(Path.Combine(path, "Overlays.json"), overlaysJArr.ToString(Formatting.Indented));
        }

        public void UpdateEdgeCoords(TsNode node)
        {
            if (minX > node.X) minX = node.X;
            if (maxX < node.X) maxX = node.X;
            if (minZ > node.Z) minZ = node.Z;
            if (maxZ < node.Z) maxZ = node.Z;
        }

        public TsNode GetNodeByUid(ulong uid)
        {
            return Nodes.ContainsKey(uid) ? Nodes[uid] : null;
        }

        public TsCountry GetCountryByTokenName(string name)
        {
            var token = ScsToken.StringToToken(name);
            return _countriesLookup.ContainsKey(token) ? _countriesLookup[token] : null;
        }

        public TsRoadLook LookupRoadLook(ulong lookId)
        {
            return _roadLookup.ContainsKey(lookId) ? _roadLookup[lookId] : null;
        }

        public TsPrefab LookupPrefab(ulong prefabId)
        {
            return _prefabLookup.ContainsKey(prefabId) ? _prefabLookup[prefabId] : null;
        }

        public TsPrefab GetPrefabDescriptor(ulong prefabId)
        {
            return LookupPrefab(prefabId);
        }

        public TsCity LookupCity(ulong cityId)
        {
            return _citiesLookup.ContainsKey(cityId) ? _citiesLookup[cityId] : null;
        }

        public List<TsFerryConnection> LookupFerryConnection(ulong ferryPortId)
        {
            return _ferryConnectionLookup.Where(item => item.StartPortToken == ferryPortId).ToList();
        }

        public void AddFerryPortLocation(ulong ferryPortId, float x, float z)
        {
            var ferry = _ferryConnectionLookup.Where(item => item.StartPortToken == ferryPortId || item.EndPortToken == ferryPortId);
            foreach (var connection in ferry)
            {
                connection.SetPortLocation(ferryPortId, x, z);
            }
        }

        public TsCity FindCity(float x, float z)
        {
            foreach (var city in Cities)
            {
                if (x >= city.X &&
                    x <= (city.X + city.Width) &&
                    z >= city.Z &&
                    z <= (city.Z + city.Height)) return city.City;
            }
            return null;
        }

        public TsCity FindNearestCity(float x, float z)
        {
            return FindNearestCityExcept(x, z, 0);
        }

        public TsCity FindNearestCityExcept(float x, float z, ulong excludedCityToken)
        {
            TsCity nearestCity = null;
            double nearestDistance = double.MaxValue;

            foreach (var cityItem in Cities)
            {
                if (cityItem.Hidden || cityItem.City == null) continue;
                if (excludedCityToken != 0 && cityItem.City.Token == excludedCityToken) continue;

                var node = GetNodeByUid(cityItem.NodeUid);
                var cityX = node?.X ?? cityItem.X;
                var cityZ = node?.Z ?? cityItem.Z;
                var dx = cityX - x;
                var dz = cityZ - z;
                var distance = (double)dx * dx + (double)dz * dz;

                if (distance >= nearestDistance) continue;

                nearestDistance = distance;
                nearestCity = cityItem.City;
            }

            return nearestCity;
        }

        public string GetEnglishCityName(TsCity city)
        {
            if (city == null) return null;

            return Localization?.GetLocaleValue(city.LocalizationToken, "en_gb") ?? city.Name;
        }

        public string GetNearestCityName(float x, float z)
        {
            return GetEnglishCityName(FindNearestCity(x, z));
        }

        public string FindCityInGameId(float x, float z)
        {
            var city = FindCity(x, z);
            if (city == null) return null;
            if (city != null)
                return ScsToken.TokenToString(city.Token);

            return null;
        }

        public void ExportBusStops(string path)
        {
            if (!Directory.Exists(path)) return;

            var busStops = new JArray();

            foreach (var bs in BusStops)
            {
                var x = new JObject();
                x["X"] = bs.X;
                x["Y"] = bs.Z;
                x["Type"] = "BusStop";
                x["City"] = FindCityInGameId(bs.X, bs.Z);

                busStops.Add(x);
            }

            File.WriteAllText(Path.Combine(path, "BusStops.json"), busStops.ToString(Formatting.Indented));
        }

        private void ParseCargoFiles()
        {
            var startTime = DateTime.Now.Ticks;

            var cargoDefDirectory = UberFileSystem.Instance.GetDirectory("def/cargo");
            if (cargoDefDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def/cargo' dir");
                return;
            }

            var cargoDefFiles = cargoDefDirectory.GetFiles(".sui");

            if (cargoDefFiles == null)
            {
                Logger.Instance.Error("Could not read  files");
                return;
            }

            cargoDefFiles.AddRange(cargoDefDirectory.GetFiles("cargo").ToArray());

            foreach (var cargoDefFilePath in cargoDefFiles)
            {
                var cargoDef = UberFileSystem.Instance.GetFile($"def/cargo/{cargoDefFilePath}");

                var data = cargoDef.Entry.Read();
                TsCargoDef cargo = MapSiiUnitToClass.Parse<TsCargoDef>(data);

                if (cargo.InGameId != null)
                {
                    if (cargo.LocalizationToken != null)
                    {
                        cargo.LocalizationToken = cargo.LocalizationToken.Replace("{", string.Empty).Replace("@", string.Empty).Replace("\"", string.Empty);

                        foreach (var locale in Localization.GetLocales())
                        {
                            var localeValue = Localization.GetLocaleValue(cargo.LocalizationToken, locale);
                            if (localeValue != null)
                            {
                                cargo.LocalizedNames.Add(locale, localeValue);
                            }
                        }

                        if (cargo.LocalizedNames.ContainsKey("en_us"))
                        {
                            cargo.Name = cargo.LocalizedNames["en_us"];
                        }
                        else
                        {
                            cargo.Name = cargo.LocalizationToken;
                        }
                    }

                    this.CargoDefs.Add(cargo);
                }
            }

            Logger.Instance.Info($"Loaded {cargoDefFiles.Count} cargo defs in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");
        }

        private void ParseCarCargoFiles()
        {
            var startTime = DateTime.Now.Ticks;
            var carCargoFile = UberFileSystem.Instance.GetFile("def/car_cargo.sii");
            var carJobFile = UberFileSystem.Instance.GetFile("def/car_job_data.sii");

            if (carCargoFile == null && carJobFile == null)
            {
                Logger.Instance.Debug("Car cargo definitions are not available");
                return;
            }

            if (carCargoFile != null)
            {
                CarCargoDefs.AddRange(MapSiiUnitToClass.ParseMany<TsCarCargoDef>(
                    carCargoFile.Entry.Read(), "car_cargo_data"));

                foreach (var cargo in CarCargoDefs.Where(x => !string.IsNullOrWhiteSpace(x.LocalizationToken)))
                {
                    cargo.LocalizationToken = NormalizeLocalizationToken(cargo.LocalizationToken);
                    cargo.Name = ResolveLocalizedName(cargo.LocalizationToken, cargo.LocalizedNames);
                }
            }
            else
            {
                Logger.Instance.Warning("Could not read 'def/car_cargo.sii'");
            }

            if (carJobFile != null)
            {
                CarJobDefs.AddRange(MapSiiUnitToClass.ParseMany<TsCarJobDef>(
                    carJobFile.Entry.Read(), "car_job_data"));

                foreach (var job in CarJobDefs.Where(x => !string.IsNullOrWhiteSpace(x.LocalizationToken)))
                {
                    job.LocalizationToken = NormalizeLocalizationToken(job.LocalizationToken);
                    job.Name = ResolveLocalizedName(job.LocalizationToken, job.LocalizedNames);
                }
            }
            else
            {
                Logger.Instance.Warning("Could not read 'def/car_job_data.sii'");
            }

            var jobsByCargoId = CarJobDefs
                .SelectMany(job => job.CargoIds.Select(cargoId => new { cargoId, job }))
                .GroupBy(x => x.cargoId)
                .ToDictionary(group => group.Key, group => group.Select(x => x.job).ToList());

            foreach (var cargo in CarCargoDefs)
            {
                List<TsCarJobDef> jobs;
                if (jobsByCargoId.TryGetValue(cargo.InGameId, out jobs))
                    cargo.Jobs.AddRange(jobs);
            }

            Logger.Instance.Info(
                $"Loaded {CarCargoDefs.Count} car cargo defs and {CarJobDefs.Count} car job defs in " +
                $"{(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");
        }

        private static string NormalizeLocalizationToken(string token)
        {
            return token.Replace("{", string.Empty)
                .Replace("@", string.Empty)
                .Replace("\"", string.Empty);
        }

        private string ResolveLocalizedName(string localizationToken, Dictionary<string, string> localizedNames)
        {
            foreach (var locale in Localization.GetLocales())
            {
                var localeValue = Localization.GetLocaleValue(localizationToken, locale);
                if (localeValue != null)
                    localizedNames[locale] = localeValue;
            }

            string englishName;
            return localizedNames.TryGetValue("en_us", out englishName)
                ? englishName
                : localizationToken;
        }

        public void ExportCargoDefs(string path)
        {
            if (!Directory.Exists(path)) return;

            File.WriteAllText(Path.Combine(path, "CargoDefs.json"), JsonConvert.SerializeObject(this.CargoDefs, Formatting.Indented));
        }

        public void ExportCarCargoDefs(string path)
        {
            if (!Directory.Exists(path)) return;

            File.WriteAllText(
                Path.Combine(path, "CarCargoDefs.json"),
                JsonConvert.SerializeObject(CarCargoDefs, Formatting.Indented));
        }

        public void ExportCarJobDefs(string path)
        {
            if (!Directory.Exists(path)) return;

            File.WriteAllText(
                Path.Combine(path, "CarJobDefs.json"),
                JsonConvert.SerializeObject(CarJobDefs, Formatting.Indented));
        }

        public void ExportCompanyDefs(string path)
        {
            if (!Directory.Exists(path)) return;

            File.WriteAllText(Path.Combine(path, "CompanyDefs.json"), JsonConvert.SerializeObject(this.CompanyDefs, Formatting.Indented));
        }

        private void ParseCompanyFiles()
        {
            var startTime = DateTime.Now.Ticks;

            var companyDefDirectory = UberFileSystem.Instance.GetDirectory("def/company");
            if (companyDefDirectory == null)
            {
                Logger.Instance.Error("Could not read 'def/company' dir");
                return;
            }

            var companyDefFiles = companyDefDirectory.GetFiles(".sui");

            if (companyDefFiles == null)
            {
                Logger.Instance.Error("Could not read  files");
                return;
            }

            companyDefFiles.AddRange(companyDefDirectory.GetFiles("cargo").ToArray());

            foreach (var companyDefFilePath in companyDefFiles)
            {
                var cargoDef = UberFileSystem.Instance.GetFile($"def/company/{companyDefFilePath}");

                var data = cargoDef.Entry.Read();
                TsCompanyDef company = MapSiiUnitToClass.Parse<TsCompanyDef>(data);

                this.CompanyDefs.Add(company);
            }

            Logger.Instance.Info($"Loaded {companyDefFiles.Count} company defs in {(DateTime.Now.Ticks - startTime) / TimeSpan.TicksPerMillisecond}ms");
        }

        public void ExportServices(string path)
        {
            if (!Directory.Exists(path)) return;

            File.WriteAllText(Path.Combine(path, "Services.json"), JsonConvert.SerializeObject(this.Services, Formatting.Indented));
        }

        public void ExportRoads(string path)
        {
            if (!Directory.Exists(path)) return;

            var roadsPath = Path.Combine(path, "roads");
            Directory.CreateDirectory(roadsPath);

            // Define chunk size (in game units)
            const int chunkSize = 2000; // Each chunk covers 2000x2000 game units

            // Group roads by spatial chunks
            var roadChunks = new Dictionary<string, List<JObject>>();

            foreach (var road in Roads)
            {
                if (road.Hidden) continue;

                var startNode = road.GetStartNode();
                var endNode = road.GetEndNode();

                if (startNode == null || endNode == null) continue;

                // Calculate which chunk this road belongs to (based on start node)
                int chunkX = (int)Math.Floor(startNode.X / chunkSize);
                int chunkZ = (int)Math.Floor(startNode.Z / chunkSize);
                string chunkKey = $"{chunkX}_{chunkZ}";

                if (!roadChunks.ContainsKey(chunkKey))
                {
                    roadChunks[chunkKey] = new List<JObject>();
                }

                var roadObj = new JObject
                {
                    ["startNode"] = new JObject
                    {
                        ["X"] = startNode.X,
                        ["Z"] = startNode.Z,
                        ["Rotation"] = startNode.Rotation
                    },
                    ["endNode"] = new JObject
                    {
                        ["X"] = endNode.X,
                        ["Z"] = endNode.Z,
                        ["Rotation"] = endNode.Rotation
                    },
                    ["width"] = road.RoadLook?.GetWidth() ?? 10,
                    ["isSecret"] = road.IsSecret,
                    ["dlcGuard"] = road.DlcGuard
                };

                // Add bezier curve points if available
                if (road.HasPoints())
                {
                    var pointsArray = new JArray();
                    foreach (var point in road.GetPoints())
                    {
                        pointsArray.Add(new JObject
                        {
                            ["X"] = point.X,
                            ["Z"] = point.Y // Y in PointF is actually Z in game coords
                        });
                    }
                    roadObj["points"] = pointsArray;
                }

                roadChunks[chunkKey].Add(roadObj);
            }

            // Save each chunk as separate file
            foreach (var chunk in roadChunks)
            {
                var chunkArray = new JArray(chunk.Value);
                File.WriteAllText(
                    Path.Combine(roadsPath, $"chunk_{chunk.Key}.json"),
                    chunkArray.ToString(Formatting.None) // No indentation to save space
                );
            }

            // Create index file with chunk metadata
            var indexArray = new JArray();
            foreach (var chunk in roadChunks)
            {
                var parts = chunk.Key.Split('_');
                indexArray.Add(new JObject
                {
                    ["chunkX"] = int.Parse(parts[0]),
                    ["chunkZ"] = int.Parse(parts[1]),
                    ["roadCount"] = chunk.Value.Count,
                    ["file"] = $"chunk_{chunk.Key}.json"
                });
            }

            File.WriteAllText(
                Path.Combine(path, "roads_index.json"),
                indexArray.ToString(Formatting.Indented)
            );

            Logger.Instance.Info($"Exported {Roads.Count} roads across {roadChunks.Count} chunks");
        }

        public void ExportPrefabs(string path)
        {
            if (!Directory.Exists(path)) return;

            var prefabsData = new JArray();

            foreach (var prefab in Prefabs)
            {
                if (prefab.Hidden) continue;

                // Get all nodes for this prefab
                var nodes = new JArray();
                foreach (var nodeUid in prefab.Nodes)
                {
                    var node = GetNodeByUid(nodeUid);
                    if (node != null)
                    {
                        nodes.Add(new JObject
                        {
                            ["X"] = node.X,
                            ["Z"] = node.Z,
                            ["Rotation"] = node.Rotation
                        });
                    }
                }

                if (nodes.Count < 3) continue; // Need at least 3 nodes for a polygon

                var prefabObj = new JObject
                {
                    ["nodes"] = nodes,
                    ["category"] = prefab.Prefab?.Category ?? "road",
                    ["isSecret"] = prefab.IsSecret,
                    ["dlcGuard"] = prefab.DlcGuard,
                    ["origin"] = prefab.Origin
                };

                prefabsData.Add(prefabObj);
            }

            File.WriteAllText(
                Path.Combine(path, "Prefabs.json"),
                prefabsData.ToString(Formatting.None) // No indentation to save space
            );

            Logger.Instance.Info($"Exported {prefabsData.Count} prefabs to Prefabs.json");
        }

        public void ExportBuildings(string path)
        {
            if (!Directory.Exists(path)) return;

            var buildingsData = new JArray();

            // Export company buildings as 3D structures
            foreach (var overlay in OverlayManager.GetOverlays())
            {
                if (overlay.OverlayType == Map.Overlays.OverlayType.Company)
                {
                    buildingsData.Add(new JObject
                    {
                        ["X"] = overlay.Position.X,
                        ["Z"] = overlay.Position.Y,
                        ["type"] = "company",
                        ["name"] = overlay.OverlayName,
                        ["dlcGuard"] = overlay.DlcGuard,
                        ["isSecret"] = overlay.IsSecret
                    });
                }
            }

            File.WriteAllText(
                Path.Combine(path, "Buildings.json"),
                buildingsData.ToString(Formatting.None)
            );

            Logger.Instance.Info($"Exported {buildingsData.Count} buildings to Buildings.json");
        }
    }
}
