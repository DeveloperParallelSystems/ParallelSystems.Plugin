using Newtonsoft.Json;

namespace ParallelSystemsPlugin.Models.Configs
{
    public class EndPrep
    {
        public string NameContains { get; set; }
        public string Value { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool MapFitting { get; set; }
    }
}
