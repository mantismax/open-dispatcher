using Newtonsoft.Json.Linq;
using System.Linq;
using System.Threading.Tasks;

namespace OpenDispatcher
{
    /// <summary>
    /// Everything the web server needs from the game goes through here.
    /// The tests swap this file for a pretend railroad.
    /// </summary>
    public static class GameBridge
    {
        public static void Log(string message) => Main.Log(message);
        public static void DebugLog(string message) => Main.DebugLog(message);

        public static Task<string> GetTracks() => RailTracks.GetTrackPointJSON();
        public static Task<string> GetStations() => Stations.GetStationJSON();
        public static string GetJunctions() => Junctions.GetJunctionPointJSON();
        public static bool IsJunction(int id) => id >= 0 && id < RailTrackRegistry.Instance.OrderedJunctions.Length;

        public static Task<int> ToggleJunction(int id) => Updater.RunOnMainThread(() =>
        {
            var junction = RailTrackRegistry.Instance.OrderedJunctions[id];
            junction.Switch(Junction.SwitchMode.REGULAR);
            return (int)junction.selectedBranch;
        });

        public static JToken? GetData(string tag)
        {
            switch (tag)
            {
            case "cars":
                return CarData.GetAllCarDataJson(true);
            case "jobs":
                return JObject.FromObject(JobData.GetAllJobData());
            case "junctions":
                return new JArray(Junctions.GetAllJunctionStates().Select(b => (int)b));
            case "player":
                return PlayerData.GetPlayerData();
            }
            if (tag.StartsWith("carguid-"))
                return CarData.GetCarGuidDataJson(tag.Substring("carguid-".Length));
            if (tag.StartsWith("trainset-"))
                return CarData.GetTrainsetDataJson(int.Parse(tag.Substring("trainset-".Length)));
            return null;
        }
    }
}
