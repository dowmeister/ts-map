using System.Collections.Generic;
using System.Globalization;
using TsMap.Utils;

namespace TsMap.TsItem
{
    public class TsCarJobDef
    {
        private string _companyDistance;

        [SiiUnitField(Name = "car_job_data")]
        public string InGameId { get; set; }

        public string Name { get; set; }

        [SiiUnitField(Name = "name")]
        public string LocalizationToken { get; set; }

        public Dictionary<string, string> LocalizedNames { get; set; } = new Dictionary<string, string>();

        [SiiUnitField(Name = "cargos[]")]
        public List<string> CargoIds { get; set; } = new List<string>();

        [SiiUnitField(Name = "vehicle_types[]")]
        public List<string> VehicleTypes { get; set; } = new List<string>();

        [SiiUnitField(Name = "source_data_contexts[]")]
        public List<string> SourceDataContexts { get; set; } = new List<string>();

        [SiiUnitField(Name = "target_data_contexts[]")]
        public List<string> TargetDataContexts { get; set; } = new List<string>();

        [SiiUnitField(Name = "customer_prio_cargo_handling")]
        public int CustomerPriorityCargoHandling { get; set; }

        [SiiUnitField(Name = "customer_prio_time")]
        public int CustomerPriorityTime { get; set; }

        [SiiUnitField(Name = "customer_prio_vehicle_appearance")]
        public int CustomerPriorityVehicleAppearance { get; set; }

        [SiiUnitField(Name = "company_distance")]
        public string CompanyDistance
        {
            get => _companyDistance;
            set
            {
                _companyDistance = value;
                ParseCompanyDistance(value);
            }
        }

        public decimal CompanyDistanceMin { get; private set; }
        public decimal CompanyDistanceMax { get; private set; }

        [SiiUnitField(Name = "required_courier_rating")]
        public decimal RequiredCourierRating { get; set; }

        [SiiUnitField(Name = "express")]
        public bool Express { get; set; }

        [SiiUnitField(Name = "reward_per_km")]
        public decimal RewardPerKm { get; set; }

        private void ParseCompanyDistance(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            var values = value.Trim('(', ')').Split(',');
            if (values.Length != 2)
                return;

            decimal min;
            decimal max;
            if (decimal.TryParse(values[0].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out min) &&
                decimal.TryParse(values[1].Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out max))
            {
                CompanyDistanceMin = min;
                CompanyDistanceMax = max;
            }
        }
    }
}
