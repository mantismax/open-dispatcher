using DV.RemoteControls;

namespace OpenDispatcher
{
    /// <summary>Only used to recognize locomotives. Nobody can drive from the map.</summary>
    public static class LocoControl
    {
        public static bool CanBeControlled(TrainCar trainCar) => trainCar.GetComponent<RemoteControllerModule>() != null;
    }
}
