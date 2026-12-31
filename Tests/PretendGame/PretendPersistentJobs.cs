using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace OpenDispatcher
{
    /// <summary>Stores cars under the same names, and in the same save format, as Persistent Jobs 4.</summary>
    public static class PretendFarCars
    {
        public enum CarType { Flatbed = 200, Boxcar = 250 }

        public static readonly Dictionary<string, JObject> SuspendedCarObjects = new Dictionary<string, JObject>();
        public static readonly Dictionary<CarType, float> TrainCarTypeToInterCouplerDistance = new Dictionary<CarType, float>
        {
            { CarType.Boxcar, 17.5f },
        };

        public static JObject Saved(string id, string guid, CarType type, float x, float z, float turn) => new JObject
        {
            { "id", id }, { "carGuid", guid }, { "type", (int)type },
            { "position", new JObject { { "x", x }, { "y", 120.5f }, { "z", z } } },
            { "rotation", new JObject { { "x", 0f }, { "y", turn }, { "z", 0f } } },
            { "bog1TrackChildInd", 3 }, { "loadedCargo", 0 },
        };

        public static void Fill()
        {
            SuspendedCarObjects["f1"] = Saved("FAR001", "f1", CarType.Boxcar, 7815f, 7790f, 90f);
            SuspendedCarObjects["f2"] = Saved("FAR002", "f2", CarType.Flatbed, 7835f, 7790f, 270f);
            // broken entries must be skipped, not stop the map
            var noPlace = Saved("BAD001", "b1", CarType.Boxcar, 0, 0, 0);
            noPlace.Remove("position");
            SuspendedCarObjects["b1"] = noPlace;
            var noName = Saved("", "b2", CarType.Boxcar, 1, 1, 0);
            SuspendedCarObjects["b2"] = noName;
            SuspendedCarObjects["b3"] = new JObject { { "id", "BAD003" }, { "carGuid", "b3" }, { "position", "nowhere" } };
        }
    }

    /// <summary>A later version that stores its cars some other way.</summary>
    public static class PretendChangedFarCars
    {
        public static readonly List<string> SuspendedCarObjects = new List<string> { "?" };
    }
}