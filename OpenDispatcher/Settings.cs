using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityModManagerNet;

namespace OpenDispatcher
{
    public class Settings : UnityModManager.ModSettings
    {
        public int port = 7245;
        public string nameOnMap = "Driver";
        public string inviteAddress = "";
        public bool showUndiscoveredLocomotives = false;
        public bool moreLogging = false;

        // What the window shows. Only refreshed at the start of a frame,
        // because Unity needs the same buttons for the whole frame.
        private bool inWorld, running, open;
        private string problem = "", code = "", routerMessage = "", note = "";
        private List<Member> waiting = new List<Member>();
        private List<Member> inside = new List<Member>();
        private string? portText;
        private bool showSettings;

        public override void Save(UnityModManager.ModEntry entry) => Save(this, entry);

        public void Draw()
        {
            if (Event.current.type == EventType.Layout) Refresh();

            GUILayout.BeginVertical(GUILayout.ExpandWidth(false));
            if (!inWorld)
                GUILayout.Label("Load a save first. The map only works once you are in the world.");
            else if (problem.Length > 0)
                GUILayout.Label(problem);
            else if (running)
                DrawLobby();

            GUILayout.Space(8);
            showSettings = GUILayout.Toggle(showSettings, "Show settings");
            if (showSettings) DrawSettings();
            GUILayout.EndVertical();
        }

        private void Refresh()
        {
            inWorld = Main.InWorld;
            running = WebServer.IsRunning;
            problem = Main.Problem;
            open = Lobby.IsOpen;
            code = Lobby.RoomCode;
            routerMessage = Reach.Message;
            waiting = Lobby.Waiting();
            inside = Lobby.Inside();
        }

        private void DrawLobby()
        {
            GUILayout.BeginHorizontal();
            if (Button("Open the map")) Application.OpenURL(Main.HostLink(Lobby.MakeHostTicket()));
            if (Button("Lobby")) Application.OpenURL(Main.HostLink(Lobby.MakeHostTicket()) + "?lobby");
            if (!open && Button("Open to friends"))
            {
                note = "";
                Main.OpenToFriends();
            }
            if (open && Button("Stop hosting"))
            {
                note = "";
                Main.StopHosting();
            }
            GUILayout.EndHorizontal();

            if (!open)
            {
                GUILayout.Label("Only you can see the map right now.");
                return;
            }

            GUILayout.Label($"Room code: {code}");
            GUILayout.Label(routerMessage, GUILayout.MaxWidth(900));

            GUILayout.BeginHorizontal();
            if (Button("Copy invite")) CopyLink(Invite.PublicLink(),
                "I don't know your public address. Wait for the check, or type the address under settings.");
            if (Button("Copy invite for my home network")) CopyLink(Invite.HomeLink(),
                "I couldn't find this computer's address on your home network.");
            if (Button("Check my port again")) Main.CheckPort();
            if (Button("New room code"))
            {
                Lobby.NewCode();
                note = "Old invites no longer work. People inside can stay.";
            }
            GUILayout.EndHorizontal();
            if (note.Length > 0) GUILayout.Label(note);

            foreach (var m in waiting)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{m.Name} wants to join", GUILayout.Width(300));
                if (Button("Let in as dispatcher")) Lobby.LetIn(m.Id, Role.Dispatcher);
                if (Button("Let in as viewer")) Lobby.LetIn(m.Id, Role.Viewer);
                if (Button("Turn away")) Lobby.SendAway(m.Id);
                GUILayout.EndHorizontal();
            }

            GUILayout.Label(inside.Count == 0 ? "Nobody else is connected." : "Connected:");
            foreach (var m in inside)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{m.Name} ({Lobby.RoleName(m.Role)}{(m.Online ? "" : ", page closed")})", GUILayout.Width(300));
                if (m.Role == Role.Viewer && Button("Make dispatcher")) Lobby.LetIn(m.Id, Role.Dispatcher);
                if (m.Role == Role.Dispatcher && Button("Make viewer")) Lobby.LetIn(m.Id, Role.Viewer);
                if (Button("Remove")) Lobby.SendAway(m.Id);
                GUILayout.EndHorizontal();
            }
        }

        private void DrawSettings()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Your name on the map", GUILayout.Width(300));
            nameOnMap = GUILayout.TextField(nameOnMap, Lobby.MaxNameLength, GUILayout.Width(250));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            portText ??= port.ToString();
            GUILayout.Label("Port (1024 to 65535)", GUILayout.Width(300));
            portText = new string(GUILayout.TextField(portText, 5, GUILayout.Width(100)).Where(c => c >= '0' && c <= '9').ToArray());
            bool valid = int.TryParse(portText, out var typed) && typed >= 1024 && typed <= 65535;
            GUI.enabled = valid && typed != port;
            if (Button("Use this port"))
            {
                port = typed;
                if (inWorld)
                {
                    Main.StopServer();
                    Main.StartServer();
                }
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Address for invites (blank finds it for you)", GUILayout.Width(300));
            inviteAddress = GUILayout.TextField(inviteAddress, 100, GUILayout.Width(250));
            GUILayout.EndHorizontal();

            bool undiscovered = GUILayout.Toggle(showUndiscoveredLocomotives, "Show locomotives you haven't discovered yet");
            if (undiscovered != showUndiscoveredLocomotives)
            {
                showUndiscoveredLocomotives = undiscovered;
                CarUpdater.ForceCarRefresh();
            }
            moreLogging = GUILayout.Toggle(moreLogging, "Write more to the log (for finding problems)");
        }

        private void CopyLink(string? link, string otherwise)
        {
            if (link == null)
            {
                note = otherwise;
                return;
            }
            // The link holds your address, so it is never shown on screen, in case you are streaming.
            GUIUtility.systemCopyBuffer = link;
            note = "Invite copied. Send it only to friends: it contains your internet address.";
        }

        private static bool Button(string text) => GUILayout.Button(text, GUILayout.ExpandWidth(false));
    }
}
