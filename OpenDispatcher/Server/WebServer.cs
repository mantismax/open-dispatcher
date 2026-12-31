using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDispatcher
{
    /// <summary>
    /// Serves the lobby and the map. Without being let in, a browser can only get
    /// the lobby page, its pictures and scripts, and the "may I join" request.
    /// </summary>
    public static class WebServer
    {
        private const string CookieName = "open-dispatcher";
        private const string ContentPolicy =
            "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
            "connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        private const int MaxBody = 1024;

        private static readonly Regex SafeName = new Regex("^[A-Za-z0-9._-]{1,80}$");
        private static readonly ConcurrentDictionary<string, byte[]?> packedFiles = new ConcurrentDictionary<string, byte[]?>();
        private static HttpListener? listener;
        private static Timer? sweeper;

        /// <summary>Makes the invite link. Set by the game side, which knows the address.</summary>
        public static Func<string?> InviteLink = () => null;

        /// <summary>Start and stop hosting, and test the port. Set by the game side, which knows the settings.</summary>
        public static Action OpenRoom = Lobby.Open;
        public static Action CloseRoom = Lobby.Close;
        public static Action CheckPort = () => { };

        public static bool IsRunning => listener?.IsListening ?? false;

        /// <summary>Throws when the port can't be used.</summary>
        public static void Start(string prefix)
        {
            Stop();
            var l = new HttpListener();
            l.Prefixes.Add(prefix);
            l.Start();
            listener = l;
            sweeper = new Timer(_ => Lobby.Sweep(), null, 5000, 5000);
            _ = Task.Run(() => Listen(l));
        }

        public static void Stop()
        {
            var l = listener;
            listener = null;
            sweeper?.Dispose();
            sweeper = null;
            Sessions.Clear();
            try { l?.Close(); } catch (Exception) { }
        }

        private static async Task Listen(HttpListener l)
        {
            while (l.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await l.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    if (!l.IsListening || listener != l) return;
                    GameBridge.Log($"Web server problem: {e.Message}");
                    await Task.Delay(200).ConfigureAwait(false);
                    continue;
                }
                _ = Task.Run(() => Answer(context));
            }
        }

        private static async Task Answer(HttpListenerContext context)
        {
            try
            {
                context.Response.Headers.Add("X-Content-Type-Options", "nosniff");
                context.Response.Headers.Add("X-Frame-Options", "DENY");
                context.Response.Headers.Add("Referrer-Policy", "no-referrer");
                context.Response.Headers.Add("Content-Security-Policy", ContentPolicy);
                await Route(context).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // A closed browser tab also ends up here, so this is only worth a quiet line.
                GameBridge.DebugLog($"Request failed: {e.GetBaseException().Message}");
                try
                {
                    context.Response.StatusCode = 500;
                    context.Response.Close();
                }
                catch (Exception)
                {
                    try { context.Response.Abort(); } catch (Exception) { }
                }
            }
        }

        private static async Task Route(HttpListenerContext context)
        {
            var request = context.Request;
            var path = request.Url!.AbsolutePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            bool isGet = request.HttpMethod == "GET";
            bool isPost = request.HttpMethod == "POST";
            string first = path.Length > 0 ? path[0] : "";

            if (!isGet && !isPost)
            {
                Empty(context, 405);
                return;
            }
            // Other web sites can't add this header, so they can't press buttons in a signed-in browser.
            if (isPost && request.Headers["X-Open-Dispatcher"] != "1")
            {
                Empty(context, 403);
                return;
            }

            if (isGet && first == "res" && path.Length == 2)
            {
                SendFile(context, path[1]);
                return;
            }
            if (isGet && first == "check" && path.Length == 2)
            {
                Empty(context, path[1] == Reach.CheckKey ? 204 : 404);
                return;
            }
            if (isGet && first == "join")
            {
                SendFile(context, "join.html");
                return;
            }
            if (isGet && first == "host" && path.Length == 2)
            {
                var hostToken = IsThisComputer(request) ? Lobby.UseHostTicket(path[1]) : null;
                if (hostToken != null) SetCookie(context, hostToken);
                context.Response.Redirect(request.Url.Query == "?lobby" ? "/#lobby" : "/");
                Empty(context, 302);
                return;
            }

            var member = Lobby.Find(ReadCookie(request), IsThisComputer(request));

            if (first == "")
            {
                SendFile(context, member?.State == MemberState.In ? "index.html" : "join.html");
                return;
            }
            if (first == "api" && path.Length == 2)
            {
                if (isGet && path[1] == "me")
                {
                    SendJson(context, Me(member));
                    return;
                }
                if (isPost && path[1] == "join")
                {
                    HandleJoin(context, member);
                    return;
                }
            }

            if (member == null || member.State != MemberState.In)
            {
                Empty(context, 401);
                return;
            }

            if (isGet)
            {
                switch (first)
                {
                case "track" when path.Length == 1:
                    SendJson(context, await GameBridge.GetTracks().ConfigureAwait(false));
                    return;
                case "station" when path.Length == 1:
                    SendJson(context, await GameBridge.GetStations().ConfigureAwait(false));
                    return;
                case "junction" when path.Length == 1:
                    SendJson(context, GameBridge.GetJunctions());
                    return;
                case "player" when path.Length == 1:
                    SendJson(context, JsonConvert.SerializeObject(GameBridge.GetData("player")));
                    return;
                case "updates" when path.Length == 2 && SafeName.IsMatch(path[1]):
                    var updates = await Sessions.GetUpdates(member, path[1]).ConfigureAwait(false);
                    if (updates == null) Empty(context, 401);
                    else SendJson(context, updates);
                    return;
                case "api" when path.Length == 2 && path[1] == "invite" && member.Role == Role.Host:
                    SendJson(context, new JObject { { "link", InviteLink() } }.ToString());
                    return;
                }
            }
            else
            {
                if (first == "junction" && path.Length == 3 && path[2] == "toggle")
                {
                    await HandleSwitch(context, member, path[1]).ConfigureAwait(false);
                    return;
                }
                if (first == "api" && path.Length == 2 && path[1] == "leave")
                {
                    Empty(context, Lobby.Leave(member) ? 204 : 404);
                    return;
                }
                if (first == "api" && path.Length == 3 && path[1] == "room")
                {
                    HandleRoom(context, member, path[2]);
                    return;
                }
                if (first == "api" && path.Length == 4 && path[1] == "people")
                {
                    HandlePerson(context, member, path[2], path[3]);
                    return;
                }
            }
            Empty(context, 404);
        }

        private static async Task HandleSwitch(HttpListenerContext context, Member member, string idText)
        {
            if (member.Role == Role.Viewer)
            {
                Empty(context, 403);
                return;
            }
            if (!int.TryParse(idText, out var id) || !GameBridge.IsJunction(id))
            {
                Empty(context, 404);
                return;
            }
            var branch = await GameBridge.ToggleJunction(id).ConfigureAwait(false);
            SendJson(context, JsonConvert.SerializeObject(branch));
        }

        private static void HandleRoom(HttpListenerContext context, Member member, string action)
        {
            if (member.Role != Role.Host)
            {
                Empty(context, 403);
                return;
            }
            switch (action)
            {
            case "open": OpenRoom(); break;
            case "close": CloseRoom(); break;
            case "new-code": Lobby.NewCode(); break;
            case "check": CheckPort(); break;
            default:
                Empty(context, 404);
                return;
            }
            Empty(context, 204);
        }

        private static void HandlePerson(HttpListenerContext context, Member member, string idText, string action)
        {
            if (member.Role != Role.Host)
            {
                Empty(context, 403);
                return;
            }
            bool done = int.TryParse(idText, out var id) && action switch
            {
                "dispatcher" => Lobby.LetIn(id, Role.Dispatcher),
                "viewer" => Lobby.LetIn(id, Role.Viewer),
                "send-away" => Lobby.SendAway(id),
                _ => false,
            };
            Empty(context, done ? 204 : 404);
        }

        private static void HandleJoin(HttpListenerContext context, Member? member)
        {
            // Someone who is already waiting or inside keeps their place.
            if (member != null && (member.State == MemberState.In || member.State == MemberState.Waiting))
            {
                SendJson(context, Me(member));
                return;
            }

            var body = ReadBody(context.Request);
            if (body == null)
            {
                Empty(context, 400);
                return;
            }
            var error = Lobby.Join(
                TextOf(body, "code"),
                TextOf(body, "name"),
                context.Request.RemoteEndPoint?.Address.ToString() ?? "",
                out var joined);
            if (joined == null)
            {
                SendJson(context, new JObject { { "error", error.ToString() } }.ToString());
                return;
            }
            SetCookie(context, joined.Token);
            SendJson(context, Me(joined));
        }

        private static string Me(Member? member)
        {
            var state = member == null ? "none" : member.State switch
            {
                MemberState.Waiting => "waiting",
                MemberState.In => "in",
                MemberState.TurnedAway => "turned-away",
                _ => "removed",
            };
            return new JObject { { "state", state }, { "name", member?.Name }, { "open", Lobby.IsOpen } }.ToString();
        }

        private static string TextOf(JObject body, string key) =>
            body.TryGetValue(key, out var value) && value.Type == JTokenType.String ? value.Value<string>() ?? "" : "";

        private static JObject? ReadBody(HttpListenerRequest request)
        {
            if (request.ContentLength64 <= 0 || request.ContentLength64 > MaxBody) return null;
            var buffer = new byte[request.ContentLength64];
            int total = 0;
            while (total < buffer.Length)
            {
                int read = request.InputStream.Read(buffer, total, buffer.Length - total);
                if (read == 0) break;
                total += read;
            }
            try
            {
                return JObject.Parse(Encoding.UTF8.GetString(buffer, 0, total));
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool IsThisComputer(HttpListenerRequest request)
        {
            var address = request.RemoteEndPoint?.Address;
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return IPAddress.IsLoopback(address);
        }

        private static string? ReadCookie(HttpListenerRequest request)
        {
            foreach (var part in (request.Headers["Cookie"] ?? "").Split(';', ','))
            {
                var pair = part.Trim();
                if (pair.StartsWith(CookieName + "=", StringComparison.Ordinal))
                    return pair.Substring(CookieName.Length + 1);
            }
            return null;
        }

        private static void SetCookie(HttpListenerContext context, string token)
        {
            context.Response.Headers.Add("Set-Cookie", $"{CookieName}={token}; Path=/; HttpOnly; SameSite=Strict");
        }

        private static string TypeOf(string name) => Path.GetExtension(name) switch
        {
            ".css" => "text/css; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".html" => "text/html; charset=utf-8",
            ".png" => "image/png",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream",
        };

        private static void SendFile(HttpListenerContext context, string name)
        {
            var bytes = SafeName.IsMatch(name) ? packedFiles.GetOrAdd(name, LoadPacked) : null;
            if (bytes == null)
            {
                packedFiles.TryRemove(name, out _); // don't let made-up names pile up
                Empty(context, 404);
                return;
            }
            context.Response.ContentType = TypeOf(name);
            context.Response.Headers.Add("Cache-Control",
                name.EndsWith(".html", StringComparison.Ordinal) ? "no-store"
                : name.StartsWith("vendor.", StringComparison.Ordinal) ? "public, max-age=604800"
                : "no-cache");
            Send(context, bytes, true);
        }

        private static byte[]? LoadPacked(string name)
        {
            using var stream = typeof(WebServer).Assembly.GetManifestResourceStream($"OpenDispatcher.frontend.{name}");
            if (stream == null) return null;
            using var plain = new MemoryStream();
            stream.CopyTo(plain);
            return Pack(plain.ToArray());
        }

        private static byte[] Pack(byte[] bytes)
        {
            using var packed = new MemoryStream();
            using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, true))
                gzip.Write(bytes, 0, bytes.Length);
            return packed.ToArray();
        }

        private static void SendJson(HttpListenerContext context, string json)
        {
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers.Add("Cache-Control", "no-store");
            var bytes = Encoding.UTF8.GetBytes(json);
            bool pack = bytes.Length > 512;
            Send(context, pack ? Pack(bytes) : bytes, pack);
        }

        private static void Send(HttpListenerContext context, byte[] bytes, bool packed)
        {
            // Every browser that can show the map understands gzip.
            if (packed) context.Response.Headers.Add("Content-Encoding", "gzip");
            context.Response.Close(bytes, false);
        }

        private static void Empty(HttpListenerContext context, int status)
        {
            context.Response.StatusCode = status;
            context.Response.Close();
        }
    }
}
