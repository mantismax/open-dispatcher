using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace OpenDispatcher
{
    /// <summary>
    /// Persistent Jobs 4 takes cars at far stations out of the world and keeps them as save data
    /// until the driver comes back. This reads where they stand. It never changes anything.
    /// </summary>
    public static class StoredCars
    {
        public const string TypeName = "PersistentJobsMod.Optimization.FarCarOpt";
        private const float UsualLength = 14f;

        public readonly struct Car
        {
            public readonly string id;
            public readonly string guid;
            public readonly int type;
            public readonly float x;
            public readonly float z;
            public readonly float rotation;
            public readonly float length;

            public Car(string id, string guid, int type, float x, float z, float rotation, float length)
            {
                this.id = id;
                this.guid = guid;
                this.type = type;
                this.x = x;
                this.z = z;
                this.rotation = rotation;
                this.length = length;
            }
        }

        private static FieldInfo? carsField;
        private static FieldInfo? lengthsField;
        private static bool warned;

        /// <summary>Pass null when Persistent Jobs is missing or too old to put cars away.</summary>
        public static void Connect(Type? farCars)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
            carsField = farCars?.GetField("SuspendedCarObjects", flags);
            lengthsField = farCars?.GetField("TrainCarTypeToInterCouplerDistance", flags);
            warned = false;
        }

        /// <summary>Call on the game's main thread.</summary>
        public static List<Car> Read()
        {
            var result = new List<Car>();
            if (carsField == null) return result;
            try
            {
                if (!(carsField.GetValue(null) is IDictionary cars)) return result;
                var lengths = ReadLengths();
                foreach (var value in cars.Values)
                {
                    if (value is JObject saved && TryRead(saved, lengths, out var car))
                        result.Add(car);
                }
            }
            catch (Exception e)
            {
                // The map must keep working even if a later Persistent Jobs changes how it stores cars.
                if (!warned) GameBridge.Log($"Couldn't read the cars Persistent Jobs has put away: {e.Message}");
                warned = true;
            }
            return result;
        }

        private static Dictionary<int, float> ReadLengths()
        {
            var result = new Dictionary<int, float>();
            if (lengthsField?.GetValue(null) is IDictionary lengths)
            {
                foreach (DictionaryEntry entry in lengths)
                    result[Convert.ToInt32(entry.Key)] = Convert.ToSingle(entry.Value);
            }
            return result;
        }

        private static bool TryRead(JObject saved, Dictionary<int, float> lengths, out Car car)
        {
            car = default;
            var id = Text(saved["id"]);
            var guid = Text(saved["carGuid"]);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(guid)) return false;
            if (!(saved["position"] is JObject position)
                || !TryNumber(position["x"], out var x) || !TryNumber(position["z"], out var z)) return false;
            TryNumber((saved["rotation"] as JObject)?["y"], out var rotation);
            int type = TryNumber(saved["type"], out var number) ? (int)number : 0;
            if (!lengths.TryGetValue(type, out var length) || length < 1) length = UsualLength;
            car = new Car(id!, guid!, type, x, z, rotation, length);
            return true;
        }

        private static string? Text(JToken? token) =>
            token != null && token.Type == JTokenType.String ? (string?)token : null;

        private static bool TryNumber(JToken? token, out float number)
        {
            number = 0;
            if (token == null || token.Type != JTokenType.Float && token.Type != JTokenType.Integer) return false;
            number = (float)token;
            return !float.IsNaN(number) && !float.IsInfinity(number);
        }
    }
}