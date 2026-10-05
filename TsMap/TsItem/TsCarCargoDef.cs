using System.Collections.Generic;
using TsMap.Utils;

namespace TsMap.TsItem
{
    public class TsCarCargoDef
    {
        [SiiUnitField(Name = "car_cargo_data")]
        public string InGameId { get; set; }

        public string Name { get; set; }

        [SiiUnitField(Name = "name")]
        public string LocalizationToken { get; set; }

        public Dictionary<string, string> LocalizedNames { get; set; } = new Dictionary<string, string>();

        [SiiUnitField(Name = "fragility")]
        public decimal Fragility { get; set; }

        [SiiUnitField(Name = "valuable")]
        public bool Valuable { get; set; }

        [SiiUnitField(Name = "icon")]
        public string Icon { get; set; }

        [SiiUnitField(Name = "accessory_data_path")]
        public string AccessoryDataPath { get; set; }

        [SiiUnitField(Name = "customer_cargo_notes_negative[]")]
        public List<string> CustomerCargoNotesNegative { get; set; } = new List<string>();

        [SiiUnitField(Name = "customer_cargo_notes_neutral[]")]
        public List<string> CustomerCargoNotesNeutral { get; set; } = new List<string>();

        [SiiUnitField(Name = "customer_cargo_notes_positive[]")]
        public List<string> CustomerCargoNotesPositive { get; set; } = new List<string>();

        public List<TsCarJobDef> Jobs { get; set; } = new List<TsCarJobDef>();
    }
}
