using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DV.Logic.Job;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace OpenDispatcher
{
    public static class Main
    {
        public static UnityModManager.ModEntry? mod;
        public static Settings settings = new Settings();
        private static readonly List<(EventInfo, Delegate)> persistentJobsEvents = new List<(EventInfo, Delegate)>();

        /// <summary>Why the map isn't available, or empty when it is.</summary>
        public static string Problem { get; private set; } = "";

        private static string? projectPage;

        /// <summary>Makes the web icon in the mod list open the map, signed in as the driver.</summary>
        public static void UpdateWebIcon()
        {
            if (mod != null)
                mod.Info.HomePage = WebServer.IsRunning ? HostLink(Lobby.IconTicket()) : projectPage;
        }

        public static string HostLink(string ticket) => $"http://127.0.0.1:{settings.port}/host/{ticket}";

        public static bool InWorld => WorldStreamingInit.Instance && WorldStreamingInit.IsLoaded;

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            mod = modEntry;
            projectPage = modEntry.Info.HomePage;
            try
            {
                settings = UnityModManager.ModSettings.Load<Settings>(modEntry) ?? new Settings();
            }
            catch (Exception e)
            {
                Warning($"Couldn't read the settings, using the normal ones: {e.Message}");
            }

            mod.OnGUI = _ => settings.Draw();
            mod.OnSaveGUI = OnSaveGUI;
            mod.OnToggle = OnToggle;
            WebServer.InviteLink = () => Invite.PublicLink();
            WebServer.OpenRoom = OpenToFriends;
            WebServer.CloseRoom = StopHosting;
            WebServer.CheckPort = CheckPort;
            return true;
        }

        private static void OnSaveGUI(UnityModManager.ModEntry modEntry)
        {
            settings.Save(modEntry);
            Lobby.SetHostName(settings.nameOnMap);
            Sessions.AddTag("cars");
        }

        private static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
        {
            Harmony harmony = new Harmony(modEntry.Info.Id);
            if (value)
            {
                harmony.PatchAll(Assembly.GetExecutingAssembly());
                WorldStreamingInit.LoadingFinished += Start;
                UnloadWatcher.UnloadRequested += Stop;
                ConnectToPersistentJobs();
                if (InWorld) Start();
            }
            else
            {
                Stop();
                UnloadWatcher.UnloadRequested -= Stop;
                WorldStreamingInit.LoadingFinished -= Start;
                DisconnectFromPersistentJobs();
                harmony.UnpatchAll(modEntry.Info.Id);
            }
            return true;
        }

        private static void Start()
        {
            Lobby.SetHostName(settings.nameOnMap);
            JobData.Reset();
            Updater.Create();
            CarUpdater.Start();
            StartServer();
        }

        private static void Stop()
        {
            StopServer();
            CarUpdater.Stop();
            Updater.Destroy();
            UpdateWebIcon();
        }

        public static void StartServer()
        {
            Problem = "";
            try
            {
                WebServer.Start($"http://*:{settings.port}/");
                Log($"The map is running on port {settings.port}.");
            }
            catch (Exception e)
            {
                WebServer.Stop();
                Problem = $"Port {settings.port} is already in use. "
                    + (UnityModManager.FindMod("RemoteDispatch")?.Active ?? false
                        ? "Turn off the Remote Dispatch mod and restart the game, or pick another port below."
                        : "Close the other program that uses it, or pick another port below.");
                Warning($"{Problem} ({e.Message})");
            }
        }

        public static void StopServer()
        {
            Lobby.Reset();
            Reach.Stop();
            WebServer.Stop();
        }

        public static void OpenToFriends()
        {
            Lobby.Open();
            CheckPort();
        }

        public static void CheckPort()
        {
            if (Lobby.IsOpen) Reach.Check(settings.port, Invite.CleanAddress(settings.inviteAddress));
        }

        public static void StopHosting()
        {
            Lobby.Close();
            Reach.Stop();
        }

        private static void ConnectToPersistentJobs()
        {
            var assembly = UnityModManager.FindMod("PersistentJobsMod")?.Assembly;
            if (assembly == null) return;
            var features = assembly.GetType("PersistentJobsMod.ModInteraction.PersistentJobsModInteractionFeatures")
                ?? assembly.GetType("PersistentJobsModInteractionFeatures"); // older versions
            var farCars = assembly.GetType(StoredCars.TypeName);
            Listen(features, "JobTracksChanged", (Action<Job>)JobData.JobPatches.UpdateJobsFromPersistentJobs);
            Listen(features, "JobCarsChanged", (Action<(Job, Car)>)JobData.JobPatches.UpdateJobCarsFromPersistentJobs);
            Listen(farCars, "SuspendCompleted", (Action)OnFarCarsChanged);
            Listen(farCars, "ResumeCompleted", (Action<string>)(_ => OnFarCarsChanged()));
            StoredCars.Connect(farCars);
            Log($"Persistent Jobs found. Cars it puts away at far stations {(farCars == null ? "can't be read in this version" : "stay on the map")}.");
        }

        private static void OnFarCarsChanged()
        {
            Sessions.AddTag("cars");
            Sessions.AddTag("jobs");
        }

        /// <summary>Listens to another mod's event, if that version of the mod has it.</summary>
        private static void Listen(Type? type, string eventName, Delegate handler)
        {
            try
            {
                var found = type?.GetEvent(eventName, BindingFlags.Public | BindingFlags.Static);
                if (found == null) return;
                found.AddEventHandler(null, handler);
                persistentJobsEvents.Add((found, handler));
            }
            catch (Exception e)
            {
                Warning($"Couldn't listen to {eventName} from Persistent Jobs: {e.Message}");
            }
        }

        private static void DisconnectFromPersistentJobs()
        {
            foreach (var (found, handler) in persistentJobsEvents) found.RemoveEventHandler(null, handler);
            persistentJobsEvents.Clear();
            StoredCars.Connect(null);
        }
        public static void Log(string message) => mod?.Logger.Log(message);

        public static void DebugLog(string message)
        {
            if (settings.moreLogging) mod?.Logger.Log(message);
        }

        public static void Warning(string message) => mod?.Logger.Warning(message);
    }

    public static class Invite
    {
        /// <summary>The link for friends anywhere, or null when the public address isn't known.</summary>
        public static string? PublicLink()
        {
            var typed = CleanAddress(Main.settings.inviteAddress);
            return Link(typed.Length > 0 ? typed : Reach.PublicAddress);
        }

        public static string? HomeLink() => Link(Reach.HomeAddress());

        private static string? Link(string? address) =>
            address == null || !Lobby.IsOpen ? null : $"http://{address}:{Main.settings.port}/join/{Lobby.RoomCode}";

        public static string CleanAddress(string text) =>
            new string((text ?? "").Where(c => c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '-')).ToArray());
    }
}
