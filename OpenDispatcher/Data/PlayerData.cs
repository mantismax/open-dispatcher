using Newtonsoft.Json.Linq;
using System;

namespace OpenDispatcher
{
    public static class PlayerData
    {
        private static World.Position previousPosition;
        private static float previousRotation;

        public static void CheckTransform()
        {
            var transform = PlayerManager.PlayerTransform;
            if (transform == null)
                return;
            var position = new World.Position(transform.position - WorldMover.currentMove);
            var rotation = transform.eulerAngles.y;
            if (!(
                ApproximatelyEquals(previousPosition.x, position.x)
                && ApproximatelyEquals(previousPosition.z, position.z)
                && ApproximatelyEquals(previousRotation, rotation)))
            {
                previousPosition = position;
                previousRotation = rotation;
                Sessions.AddTag("player");
            }
        }

        private static bool ApproximatelyEquals(float f1, float f2)
        {
            var delta = f1 - f2;
            return delta > -1e-3 && delta < 1e-3;
        }

        // The name comes from the settings, never from Steam, so nobody's account name is shared.
        public static JObject GetPlayerData() => new JObject
        {
            {
                Lobby.HostName,
                new JObject
                {
                    { "color", "aqua" },
                    { "position", previousPosition.ToLatLon().ToJson() },
                    { "rotation", Math.Round(previousRotation, 2) },
                }
            },
        };
    }
}
