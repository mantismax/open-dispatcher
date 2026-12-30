using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpenDispatcher
{
    public enum Role { Viewer, Dispatcher, Host }

    public enum MemberState { Waiting, In, TurnedAway, Removed }

    public enum JoinError { None, Closed, WrongCode, BadName, Busy, TooManyTries }

    public sealed class Member
    {
        public int Id;
        public string Name = "";
        public string Token = "";
        public string Address = "";
        public Role Role;
        public MemberState State;
        public DateTime LastSeen;
        public bool Online;
    }

    /// <summary>
    /// Who may use the map. Nobody gets in without the host letting them in,
    /// and everything here is forgotten when the game quits.
    /// </summary>
    public static class Lobby
    {
        public const int MaxNameLength = 24;
        private const int MaxInside = 16;
        private const int MaxWaiting = 8;
        private const int MaxWaitingPerAddress = 3;
        private const int MaxTriesPerMinute = 10;
        private const int MaxRemembered = 200;
        // Browsers slow down hidden tabs to one request a minute, so stay well above that.
        private static readonly TimeSpan WaitingTimeout = TimeSpan.FromSeconds(150);
        private static readonly TimeSpan OnlineTimeout = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan HostTicketLifetime = TimeSpan.FromSeconds(60);

        // No I, O, 0 or 1: they are easy to mix up. 32 characters, so a random byte maps evenly.
        private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        private static readonly object gate = new object();
        private static readonly List<Member> members = new List<Member>();
        private static readonly List<string> hostTokens = new List<string>();
        private static readonly Dictionary<string, Queue<DateTime>> tries = new Dictionary<string, Queue<DateTime>>();
        private static readonly Member host = new Member { Id = 0, Role = Role.Host, State = MemberState.In, Name = "Driver" };
        private static string hostTicket = "";
        private static string iconTicket = "";
        private static DateTime hostTicketExpires;
        private static int nextId = 1;

        /// <summary>Raised (on any thread) when the list of people or a role changes.</summary>
        public static event Action? Changed;

        /// <summary>Raised (on any thread) when someone loses access.</summary>
        public static event Action<Member>? LostAccess;

        public static bool IsOpen { get; private set; }
        public static string RoomCode { get; private set; } = "";

        public static void SetHostName(string name)
        {
            var clean = CleanName(name);
            lock (gate) host.Name = clean.Length == 0 ? "Driver" : clean;
            Changed?.Invoke();
        }

        public static string HostName { get { lock (gate) return host.Name; } }

        public static void Open()
        {
            lock (gate)
            {
                if (IsOpen) return;
                RoomCode = MakeCode();
                IsOpen = true;
            }
            Changed?.Invoke();
        }

        /// <summary>Sends everyone but the host away and stops taking new people.</summary>
        public static void Close()
        {
            List<Member> lost;
            lock (gate)
            {
                IsOpen = false;
                RoomCode = "";
                lost = members.Where(m => m.State == MemberState.In).ToList();
                foreach (var m in members) m.State = MemberState.Removed;
                members.Clear();
                tries.Clear();
            }
            foreach (var m in lost) LostAccess?.Invoke(m);
            Changed?.Invoke();
        }

        /// <summary>Close, and also sign the host's own browser out.</summary>
        public static void Reset()
        {
            Close();
            lock (gate)
            {
                hostTokens.Clear();
                hostTicket = "";
                iconTicket = "";
            }
        }

        /// <summary>Makes old invite links stop working. People already inside stay.</summary>
        public static void NewCode()
        {
            lock (gate)
            {
                if (!IsOpen) return;
                RoomCode = MakeCode();
            }
            Changed?.Invoke();
        }

        public static JoinError Join(string code, string name, string address, out Member? member)
        {
            member = null;
            lock (gate)
            {
                if (!IsOpen) return JoinError.Closed;
                if (!CountTry(address)) return JoinError.TooManyTries;
                if (!SameText(NormalizeCode(code), NormalizeCode(RoomCode))) return JoinError.WrongCode;
                var clean = CleanName(name);
                if (clean.Length == 0) return JoinError.BadName;

                var waiting = members.Where(m => m.State == MemberState.Waiting).ToList();
                if (waiting.Count >= MaxWaiting
                    || waiting.Count(m => m.Address == address) >= MaxWaitingPerAddress
                    || members.Count(m => m.State == MemberState.In) >= MaxInside
                    || members.Count >= MaxRemembered)
                {
                    return JoinError.Busy;
                }

                member = new Member
                {
                    Id = nextId++,
                    Name = UniqueName(clean),
                    Token = MakeToken(),
                    Address = address,
                    Role = Role.Viewer,
                    State = MemberState.Waiting,
                    LastSeen = DateTime.UtcNow,
                    Online = true,
                };
                members.Add(member);
            }
            Changed?.Invoke();
            return JoinError.None;
        }

        /// <summary>Finds who a browser belongs to, and notes that they are still there.</summary>
        public static Member? Find(string? token, bool isThisComputer)
        {
            if (string.IsNullOrEmpty(token)) return null;
            Member? found = null;
            bool cameBack = false;
            lock (gate)
            {
                // The host's key only works on the computer that runs the game.
                if (isThisComputer && hostTokens.Any(t => SameText(t, token!)))
                    found = host;
                else
                    found = members.FirstOrDefault(m => SameText(m.Token, token!));
                if (found == null) return null;
                found.LastSeen = DateTime.UtcNow;
                if (!found.Online)
                {
                    found.Online = true;
                    cameBack = found.State == MemberState.In;
                }
            }
            if (cameBack) Changed?.Invoke();
            return found;
        }

        public static bool LetIn(int id, Role role)
        {
            if (role == Role.Host) return false;
            lock (gate)
            {
                var m = members.Find(p => p.Id == id && (p.State == MemberState.Waiting || p.State == MemberState.In));
                if (m == null) return false;
                if (m.State == MemberState.Waiting && members.Count(p => p.State == MemberState.In) >= MaxInside) return false;
                m.Role = role;
                m.State = MemberState.In;
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>Turns away someone who is waiting, or removes someone who is inside.</summary>
        public static bool SendAway(int id)
        {
            Member? m;
            bool wasIn;
            lock (gate)
            {
                m = members.Find(p => p.Id == id && (p.State == MemberState.Waiting || p.State == MemberState.In));
                if (m == null) return false;
                wasIn = m.State == MemberState.In;
                m.State = wasIn ? MemberState.Removed : MemberState.TurnedAway;
            }
            if (wasIn) LostAccess?.Invoke(m);
            Changed?.Invoke();
            return true;
        }

        /// <summary>Someone chose to leave. Their browser is forgotten right away.</summary>
        public static bool Leave(Member member)
        {
            bool wasIn;
            lock (gate)
            {
                if (!members.Remove(member)) return false;
                wasIn = member.State == MemberState.In;
                member.State = MemberState.Removed;
            }
            if (wasIn) LostAccess?.Invoke(member);
            Changed?.Invoke();
            return true;
        }

        public static List<Member> Waiting()
        {
            lock (gate) return members.Where(m => m.State == MemberState.Waiting).Select(Copy).ToList();
        }

        public static List<Member> Inside()
        {
            lock (gate) return members.Where(m => m.State == MemberState.In).Select(Copy).ToList();
        }

        /// <summary>A one-time key that signs the host's own browser in.</summary>
        public static string MakeHostTicket()
        {
            lock (gate)
            {
                hostTicket = MakeToken();
                hostTicketExpires = DateTime.UtcNow + HostTicketLifetime;
                return hostTicket;
            }
        }

        /// <summary>The key behind the web icon in the mod list. It waits there until it is used, then a new one takes its place.</summary>
        public static string IconTicket()
        {
            lock (gate)
            {
                if (iconTicket.Length == 0) iconTicket = MakeToken();
                return iconTicket;
            }
        }

        public static string? UseHostTicket(string ticket)
        {
            lock (gate)
            {
                if (hostTicket.Length > 0 && DateTime.UtcNow <= hostTicketExpires && SameText(ticket, hostTicket))
                    hostTicket = "";
                else if (iconTicket.Length > 0 && SameText(ticket, iconTicket))
                    iconTicket = "";
                else
                    return null;
                var token = MakeToken();
                hostTokens.Add(token);
                if (hostTokens.Count > 5) hostTokens.RemoveAt(0);
                return token;
            }
        }

        /// <summary>What one person's page shows in its People list.</summary>
        public static JObject PeopleFor(Member viewer)
        {
            lock (gate)
            {
                var people = new JArray(PersonJson(host, viewer));
                foreach (var m in members.Where(m => m.State == MemberState.In))
                    people.Add(PersonJson(m, viewer));
                var result = new JObject
                {
                    { "you", new JObject { { "name", viewer.Name }, { "role", RoleName(viewer.Role) } } },
                    { "people", people },
                };
                if (viewer.Role == Role.Host)
                {
                    result.Add("open", IsOpen);
                    result.Add("code", RoomCode);
                    result.Add("router", Reach.Message);
                    result.Add("waiting", new JArray(members
                        .Where(m => m.State == MemberState.Waiting)
                        .Select(m => PersonJson(m, viewer))));
                }
                return result;
            }
        }

        /// <summary>Forgets people who gave up waiting and marks people who closed the page.</summary>
        public static void Sweep()
        {
            bool changed = false;
            lock (gate)
            {
                var now = DateTime.UtcNow;
                changed |= members.RemoveAll(m => m.State == MemberState.Waiting && now - m.LastSeen > WaitingTimeout) > 0;
                foreach (var m in members.Where(m => m.State == MemberState.In && m.Online && now - m.LastSeen > OnlineTimeout))
                {
                    m.Online = false;
                    changed = true;
                }
                // Keep the reason for a while so their page can show it, then forget them.
                members.RemoveAll(m => (m.State == MemberState.TurnedAway || m.State == MemberState.Removed)
                    && now - m.LastSeen > WaitingTimeout);
                foreach (var address in tries.Where(kvp => kvp.Value.All(t => now - t > TimeSpan.FromMinutes(1))).Select(kvp => kvp.Key).ToList())
                    tries.Remove(address);
            }
            if (changed) Changed?.Invoke();
        }

        public static string CleanName(string? name)
        {
            var sb = new StringBuilder();
            foreach (var c in name ?? "")
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')
                    sb.Append(c);
                else if (char.IsWhiteSpace(c) && sb.Length > 0 && sb[sb.Length - 1] != ' ')
                    sb.Append(' ');
                if (sb.Length >= MaxNameLength) break;
            }
            return sb.ToString().Trim();
        }

        public static string RoleName(Role role) => role switch
        {
            Role.Host => "host",
            Role.Dispatcher => "dispatcher",
            _ => "viewer",
        };

        private static JObject PersonJson(Member m, Member viewer) => new JObject
        {
            { "id", m.Id },
            { "name", m.Name },
            { "role", RoleName(m.Role) },
            { "online", m.Role == Role.Host || m.Online },
            { "you", m.Id == viewer.Id },
        };

        private static Member Copy(Member m) => new Member
        {
            Id = m.Id,
            Name = m.Name,
            Role = m.Role,
            State = m.State,
            Online = m.Online,
        };

        private static bool CountTry(string address)
        {
            var now = DateTime.UtcNow;
            if (!tries.TryGetValue(address, out var times))
                tries[address] = times = new Queue<DateTime>();
            while (times.Count > 0 && now - times.Peek() > TimeSpan.FromMinutes(1))
                times.Dequeue();
            if (times.Count >= MaxTriesPerMinute) return false;
            times.Enqueue(now);
            return true;
        }

        private static string UniqueName(string name)
        {
            bool Taken(string n) => string.Equals(n, host.Name, StringComparison.OrdinalIgnoreCase)
                || members.Any(m => (m.State == MemberState.In || m.State == MemberState.Waiting)
                    && string.Equals(m.Name, n, StringComparison.OrdinalIgnoreCase));
            if (!Taken(name)) return name;
            for (int i = 2; ; i++)
                if (!Taken($"{name} {i}")) return $"{name} {i}";
        }

        private static string NormalizeCode(string? code) =>
            new string((code ?? "").Take(64).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

        private static string MakeCode()
        {
            var chars = RandomBytes(8).Select(b => CodeAlphabet[b % CodeAlphabet.Length]).ToArray();
            return new string(chars, 0, 4) + "-" + new string(chars, 4, 4);
        }

        private static string MakeToken() => BitConverter.ToString(RandomBytes(32)).Replace("-", "").ToLowerInvariant();

        private static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return bytes;
        }

        // Takes the same time whether or not the text matches, so it can't be guessed bit by bit.
        private static bool SameText(string a, string b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
