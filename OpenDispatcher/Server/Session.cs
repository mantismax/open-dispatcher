using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace OpenDispatcher
{
    /// <summary>One session per open map page. Holds what changed since that page last asked.</summary>
    public static class Sessions
    {
        private const int MaxPagesPerMember = 4;
        private static readonly TimeSpan SessionTimeout = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan PollTime = TimeSpan.FromSeconds(20);
        private static readonly object allSessionsLock = new object();
        private static readonly Dictionary<string, Session> allSessions = new Dictionary<string, Session>();
        private static readonly string[] BaseTags = { "people", "cars", "jobs", "junctions", "player" };

        private class Session
        {
            public readonly Member member;
            public readonly AsyncSet<string> pendingTags = new AsyncSet<string>();
            public readonly Stopwatch timeSinceLastFetch = Stopwatch.StartNew();

            public Session(Member member)
            {
                this.member = member;
                foreach (var tag in BaseTags) pendingTags.Add(tag);
            }
        }

        static Sessions()
        {
            Lobby.Changed += () => AddTag("people");
            Lobby.LostAccess += Drop;
        }

        public static void AddTag(string tag)
        {
            lock (allSessionsLock)
            {
                foreach (var key in allSessions.Where(kvp => kvp.Value.timeSinceLastFetch.Elapsed > SessionTimeout).Select(kvp => kvp.Key).ToList())
                    allSessions.Remove(key);
                foreach (var session in allSessions.Values)
                    session.pendingTags.Add(tag);
            }
        }

        public static void Clear()
        {
            lock (allSessionsLock)
            {
                foreach (var session in allSessions.Values) session.pendingTags.Add("people");
                allSessions.Clear();
            }
        }

        private static void Drop(Member member)
        {
            lock (allSessionsLock)
            {
                foreach (var kvp in allSessions.Where(kvp => kvp.Value.member == member).ToList())
                {
                    // wakes a request that is waiting for news, so the page finds out right away
                    kvp.Value.pendingTags.Add("people");
                    allSessions.Remove(kvp.Key);
                }
            }
        }

        private static async Task<IEnumerable<string>> GetTags(Member member, string sessionId)
        {
            Session? session;
            lock (allSessionsLock)
            {
                var key = $"{member.Id}/{sessionId}";
                if (!allSessions.TryGetValue(key, out session))
                {
                    var mine = allSessions.Where(kvp => kvp.Value.member == member)
                        .OrderByDescending(kvp => kvp.Value.timeSinceLastFetch.Elapsed).ToList();
                    if (mine.Count >= MaxPagesPerMember)
                        allSessions.Remove(mine[0].Key);
                    session = new Session(member);
                    allSessions.Add(key, session);
                }
                session.timeSinceLastFetch.Restart();
            }

            var tags = new HashSet<string>(session.pendingTags.TakeAll());
            if (tags.Count > 0)
                return tags;

            var (success, tag) = await session.pendingTags.TryTakeAsync(PollTime).ConfigureAwait(false);
            return success ? new[] { tag } : new string[0];
        }

        /// <returns>The changes as JSON, or null when this person lost access while waiting.</returns>
        public static async Task<string?> GetUpdates(Member member, string sessionId)
        {
            var tags = await GetTags(member, sessionId).ConfigureAwait(false);
            if (member.State != MemberState.In)
                return null;
            var updates = new JObject();
            foreach (var tag in tags)
            {
                try
                {
                    var data = tag == "people" ? Lobby.PeopleFor(member) : GameBridge.GetData(tag);
                    if (data != null) updates[tag] = data;
                }
                catch (Exception e)
                {
                    // One broken part (often caused by another mod) shouldn't stop the whole map.
                    GameBridge.Log($"Couldn't read '{tag}' from the game: {e.GetBaseException().Message}");
                }
            }
            return JsonConvert.SerializeObject(updates);
        }
    }
}
