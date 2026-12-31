using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDispatcher
{
    /// <summary>A tiny railroad that stands in for the game.</summary>
    public static class GameBridge
    {
        public static readonly int[] Switches = { 0, 1, 0 };
        private static double angle;

        public static void Log(string message) => Console.Error.WriteLine(message);
        public static void DebugLog(string message) => Console.Error.WriteLine("debug: " + message);
        public static bool IsJunction(int id) => id >= 0 && id < Switches.Length;

        public static Task<string> GetTracks()
        {
            var tracks = new JObject();
            for (int j = 0; j < Switches.Length; j++)
            {
                double y = 0.070 + j * 0.0010;
                tracks[$"#Y-{j}-in"] = Line(y, 0.070, y, 0.0710);
                tracks[$"HB-A-0{j}-I"] = Line(y, 0.0710, y + 0.0003, 0.0725);
                tracks[$"HB-B-0{j}-O"] = Line(y, 0.0710, y - 0.0003, 0.0725);
            }
            return Task.FromResult(JsonConvert.SerializeObject(tracks));
        }

        public static Task<string> GetStations()
        {
            var all = new JArray();
            void Add(string id, string name, double y, double x) =>
                all.Add(new JObject { { "id", id }, { "name", name }, { "position", new JArray(y, x) } });
            Add("HB", "Harbor", 0.0710, 0.0712);
            Add("HMB", "Harbor Military Base", 0.0711, 0.0713); // right next to the other one
            Add("SM", "Steel Mill", 0.110, 0.040);
            Add("CP", "Coal Power Plant", 0.040, 0.110);
            Add("CME", "Coal Mine East", 0.105, 0.120);
            Add("CMS", "Coal Mine South", 0.030, 0.045);
            Add("ZZ", "<img src=y onerror=alert(1)>", 0.060, 0.020);
            return Task.FromResult(JsonConvert.SerializeObject(all));
        }

        private static JArray Line(double y1, double x1, double y2, double x2)
        {
            var points = new JArray();
            for (int i = 0; i <= 8; i++)
                points.Add(new JArray(y1 + (y2 - y1) * i / 8, x1 + (x2 - x1) * i / 8));
            return points;
        }

        public static string GetJunctions()
        {
            var all = new JArray();
            for (int j = 0; j < Switches.Length; j++)
                all.Add(new JObject
                {
                    { "position", new JArray(0.070 + j * 0.0010, 0.0710) },
                    { "branches", new JArray($"HB-A-0{j}-I", $"HB-B-0{j}-O") },
                    { "id", $"HB-J{j}" },
                });
            return JsonConvert.SerializeObject(all);
        }

        public static Task<int> ToggleJunction(int id)
        {
            Switches[id] = 1 - Switches[id];
            Sessions.AddTag("junctions");
            return Task.FromResult(Switches[id]);
        }

        private static JObject Car(double x, bool loco) => new JObject
        {
            { "guid", loco ? "g1" : "g2" }, { "length", 14 }, { "position", new JArray(0.070, x) }, { "rotation", 90 },
        };

        public static JToken? GetData(string tag)
        {
            switch (tag)
            {
            case "cars":
                var cars = new JObject { { "L-001", Car(0.0703, true) }, { "BOX123", Car(0.07045, false) } };
                foreach (var car in StoredCars.Read())
                    cars[car.id] = new JObject
                    {
                        { "guid", car.guid }, { "length", (int)car.length }, { "rotation", car.rotation }, { "stored", true },
                        { "position", new JArray(car.z * 360 / 40e6, car.x * 360 / 40e6) },
                    };
                return cars;
            case "jobs":
                var jobs = new JObject { { "HB-FH-01", new JObject {
                    { "originYardId", "HB" }, { "destinationYardId", "SM" },
                    { "tasks", new JArray(new JObject { { "startTrack", "HB-A-00-I" }, { "destinationTrack", "HB-B-00-O" }, { "cars", new JArray("BOX123") } }) },
                    { "requiredLicenses", new JArray("Hazmat1") }, { "length", 14.0 }, { "mass", 40.0 }, { "basePayment", 12000 }, { "isActive", true } } } };
                int number = 1;
                foreach (var yard in new[] { "CP", "CME", "CMS" })
                    jobs[$"HB-FH-1{number}"] = new JObject {
                        { "originYardId", "HB" }, { "destinationYardId", yard },
                        { "tasks", new JArray(new JObject { { "startTrack", "HB-A-01-I" }, { "destinationTrack", $"{yard}-B-01-O" }, { "cars", new JArray($"FAR00{number++}") } }) },
                        { "requiredLicenses", new JArray() }, { "length", 17.0 }, { "mass", 30.0 }, { "basePayment", 9000 }, { "isActive", false } };
                return jobs;
            case "junctions": return new JArray(Switches);
            case "player":
                angle = (angle + 5) % 360;
                return new JObject { { Lobby.HostName, new JObject { { "color", "aqua" }, { "position", new JArray(0.0701, 0.0703) }, { "rotation", angle } } } };
            case "broken": throw new InvalidOperationException("pretend problem");
            }
            return null;
        }
    }

    public static class Program
    {
        private static readonly List<string> routerCalls = new List<string>();
        private static string mode = "normal";

        // The test script types commands, and gets one line of JSON back for each.
        public static int Main(string[] args)
        {
            int port = int.Parse(args[0]);
            var router = new HttpListener();
            router.Prefixes.Add($"http://localhost:{port + 1}/");
            router.Start();
            _ = Task.Run(() => PretendRouter(router));
            WebServer.InviteLink = () => Lobby.IsOpen ? $"http://203.0.113.5:{port}/join/{Lobby.RoomCode}" : null;
            WebServer.Start($"http://localhost:{port}/");
            Reach.CanReach = (address, _) => mode == "normal" || address == "typed.example";
            WebServer.CheckPort = () => Reach.Check(port, "");
            Reply(new JObject { { "ready", true } });

            string? line;
            while ((line = Console.ReadLine()) != null)
            {
                var words = line.Split(' ');
                switch (words[0])
                {
                case "open": Lobby.Open(); break;
                case "close": Lobby.Close(); break;
                case "reset": Lobby.Reset(); break;
                case "code": Lobby.NewCode(); break;
                case "sweep": Lobby.Sweep(); break;
                case "name": Lobby.SetHostName(line.Substring(5)); break;
                case "tag": Sessions.AddTag(words[1]); break;
                case "far-cars": // what Persistent Jobs has put away: none, some, or stored in a way we don't know
                    PretendFarCars.SuspendedCarObjects.Clear();
                    if (words[1] == "some") PretendFarCars.Fill();
                    StoredCars.Connect(words[1] == "missing" ? null : words[1] == "changed" ? typeof(PretendChangedFarCars) : typeof(PretendFarCars));
                    Sessions.AddTag("cars");
                    Reply(new JObject { { "read", new JArray(StoredCars.Read().ConvertAll(c => new JObject {
                        { "id", c.id }, { "guid", c.guid }, { "x", c.x }, { "z", c.z }, { "rotation", c.rotation }, { "length", c.length } })) } });
                    continue;
                case "ticket": Reply(new JObject { { "ticket", Lobby.MakeHostTicket() } }); continue;
                case "icon": Reply(new JObject { { "ticket", Lobby.IconTicket() } }); continue;
                case "restart": WebServer.Start($"http://localhost:{port}/"); break;
                case "server-off": WebServer.Stop(); break;
                case "router-mode":
                    mode = words[1];
                    lock (routerCalls) routerCalls.Clear();
                    Reach.FindRouters = () => mode == "none" ? new Uri[0] : new[] { new Uri($"http://localhost:{port + 1}/desc.xml") };
                    break;
                case "real-check": Reply(new JObject { { "works", Reach.AskOwnPage("localhost", port) }, { "wrong", Reach.AskOwnPage("localhost", port + 1) }, { "nobody", Reach.AskOwnPage("localhost", port + 2) } }); continue;
                case "port-check": Reach.Check(port, words.Length > 1 ? words[1] : ""); break;
                case "port-stop": Reach.Stop(); break;
                case "real-search": // only asks; changes nothing on the router
                    var pages = new List<Uri>(Reach.FindRouters());
                    Reply(new JObject { { "routers", pages.Count }, { "home", Reach.HomeAddress() != null } });
                    continue;
                case "quit": WebServer.Stop(); return 0;
                }
                JArray calls;
                lock (routerCalls) calls = new JArray(routerCalls);
                Reply(new JObject
                {
                    { "open", Lobby.IsOpen }, { "code", Lobby.RoomCode }, { "switches", new JArray(GameBridge.Switches) },
                    { "port", Reach.State.ToString() }, { "portMessage", Reach.Message },
                    { "address", Reach.PublicAddress }, { "calls", calls },
                });
            }
            return 0;
        }

        private static void Reply(JObject answer) => Console.WriteLine(answer.ToString(Formatting.None));

        private static void PretendRouter(HttpListener listener)
        {
            while (true)
            {
                var context = listener.GetContext();
                var action = (context.Request.Headers["SOAPAction"] ?? "").Trim('"');
                action = action.Substring(action.IndexOf('#') + 1);
                new StreamReader(context.Request.InputStream).ReadToEnd();
                string answer;
                int error = 0;
                if (context.Request.HttpMethod == "GET")
                {
                    answer = "<?xml version=\"1.0\"?><root xmlns=\"urn:schemas-upnp-org:device-1-0\"><device><serviceList><service>"
                        + "<serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>/control</controlURL>"
                        + "</service></serviceList></device></root>";
                }
                else
                {
                    lock (routerCalls) routerCalls.Add(action);
                    var inner = "";
                    switch (action)
                    {
                    case "GetExternalIPAddress":
                        inner = $"<NewExternalIPAddress>{(mode == "shared" ? "100.72.3.4" : "203.0.113.5")}</NewExternalIPAddress>";
                        break;
                    default: error = 501; break; // the mod must never ask for anything else
                    }
                    answer = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body>"
                        + (error == 0
                            ? $"<u:{action}Response xmlns:u=\"urn:schemas-upnp-org:service:WANIPConnection:1\">{inner}</u:{action}Response>"
                            : $"<s:Fault><detail><UPnPError xmlns=\"urn:schemas-upnp-org:control-1-0\"><errorCode>{error}</errorCode><errorDescription>Pretend</errorDescription></UPnPError></detail></s:Fault>")
                        + "</s:Body></s:Envelope>";
                }
                context.Response.StatusCode = error == 0 ? 200 : 500;
                context.Response.ContentType = "text/xml";
                context.Response.Close(System.Text.Encoding.UTF8.GetBytes(answer), true);
            }
        }
    }
}
