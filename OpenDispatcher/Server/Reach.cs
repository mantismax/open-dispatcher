using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace OpenDispatcher
{
    public enum ReachState { Off, Checking, Works, Unsure, NoAddress }

    /// <summary>
    /// Finds the public address for the invite and tests whether friends can reach this computer.
    /// It never changes anything on the router: the player opens the port there by hand.
    /// </summary>
    public static class Reach
    {
        private const int MaxReply = 512 * 1024;
        private static int run;

        public static ReachState State { get; private set; } = ReachState.Off;
        public static string Message { get; private set; } = "";

        /// <summary>The address for invites, or null when it isn't known.</summary>
        public static string? PublicAddress { get; private set; }

        /// <summary>Finds description pages of routers on this network. Replaced in tests.</summary>
        public static Func<IEnumerable<Uri>> FindRouters = SearchNetwork;

        /// <summary>
        /// Tries this game's own page through the public address. Some routers never allow that
        /// from inside the home, so "no" means "not sure", but "yes" is certain. Replaced in tests.
        /// </summary>
        public static Func<string, int, bool> CanReach = AskOwnPage;

        /// <summary>Proves that an answer came from this game and not from another device.</summary>
        public static readonly string CheckKey = Guid.NewGuid().ToString("N");

        public static bool AskOwnPage(string address, int port)
        {
            try
            {
                var request = WebRequest.CreateHttp($"http://{address}:{port}/check/{CheckKey}");
                request.Proxy = null;
                request.AllowAutoRedirect = false;
                request.KeepAlive = false;
                request.Timeout = 3000;
                using var response = (HttpWebResponse)request.GetResponse();
                return response.StatusCode == HttpStatusCode.NoContent;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <param name="typedAddress">The address from the settings, or empty to ask the router for it.</param>
        public static void Check(int port, string typedAddress)
        {
            int mine = Interlocked.Increment(ref run);
            PublicAddress = typedAddress.Length > 0 ? typedAddress : null;
            Set(ReachState.Checking, "Checking whether friends can reach you...");
            _ = Task.Run(() =>
            {
                string? address = typedAddress.Length > 0 ? typedAddress : AskRouters();
                bool isShared = IPAddress.TryParse(address ?? "", out var parsed) && typedAddress.Length == 0 && !IsPublic(parsed);
                bool works = address != null && !isShared && CanReach(address, port);
                if (mine != run) return; // stopped or checked again in the meantime

                PublicAddress = isShared ? null : address;
                if (isShared)
                    Set(ReachState.NoAddress, "Your router isn't directly on the internet, so friends outside your home can't reach it. "
                        + "Your internet provider or a second router is in between.");
                else if (address == null)
                    Set(ReachState.NoAddress, "I couldn't find your public address. Type it under settings in the mod menu (Ctrl+F10).");
                else if (works)
                    Set(ReachState.Works, "I checked your port, and friends can join from anywhere.");
                else
                    Set(ReachState.Unsure, $"I couldn't confirm that your port is open. On your router, forward TCP port {port} "
                        + $"to this computer ({HomeAddress() ?? "its home address"}), then check again. "
                        + "If you already did, try the invite on a phone with Wi-Fi off to be sure.");
                GameBridge.Log($"Port check: {State}.");
            });
        }

        public static void Stop()
        {
            Interlocked.Increment(ref run);
            PublicAddress = null;
            Set(ReachState.Off, "");
        }

        private static void Set(ReachState state, string message)
        {
            Message = message;
            State = state;
            Sessions.AddTag("people"); // the lobby panel shows the message
        }

        /// <summary>Only asks "what is your public address?".</summary>
        private static string? AskRouters()
        {
            try
            {
                foreach (var page in FindRouters())
                {
                    try
                    {
                        var xml = Parse(Request(page, null, null));
                        var baseText = Text(xml, "URLBase");
                        var root = Uri.TryCreate(baseText, UriKind.Absolute, out var given) && given.Host == page.Host ? given : page;
                        foreach (XmlNode service in xml.SelectNodes("//*[local-name()='service']")!)
                        {
                            var type = Text(service, "serviceType");
                            if (!type.Contains(":WANIPConnection:") && !type.Contains(":WANPPPConnection:")) continue;
                            var control = new Uri(root, Text(service, "controlURL"));
                            if (control.Host != page.Host || control.Scheme != "http") continue;
                            try
                            {
                                var address = Text(Parse(AskAddress(control, type)), "NewExternalIPAddress");
                                if (IPAddress.TryParse(address, out var parsed) && !parsed.Equals(IPAddress.Any))
                                    return parsed.ToString();
                            }
                            catch (WebException)
                            {
                                // this connection isn't in use, try the next one
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        GameBridge.DebugLog($"Router page skipped: {e.Message}");
                    }
                }
            }
            catch (Exception e)
            {
                GameBridge.DebugLog($"Couldn't look for the router: {e.Message}");
            }
            return null;
        }

        private static string AskAddress(Uri control, string service)
        {
            const string action = "GetExternalIPAddress";
            return Request(control, $"\"{service}#{action}\"",
                "<?xml version=\"1.0\"?>\r\n<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" "
                + "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>"
                + $"<u:{action} xmlns:u=\"{SecurityElement.Escape(service)}\"></u:{action}></s:Body></s:Envelope>");
        }

        private static IEnumerable<Uri> SearchNetwork()
        {
            var found = new List<Uri>();
            var sockets = new List<Socket>();
            var targets = new[]
            {
                "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
                "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
                "urn:schemas-upnp-org:service:WANIPConnection:1",
                "urn:schemas-upnp-org:service:WANPPPConnection:1",
            };
            try
            {
                foreach (var local in LocalAddresses())
                {
                    try
                    {
                        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                        socket.Bind(new IPEndPoint(local, 0));
                        sockets.Add(socket);
                        foreach (var target in targets)
                        {
                            var ask = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\n"
                                + $"MAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {target}\r\n\r\n");
                            socket.SendTo(ask, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                        }
                    }
                    catch (SocketException)
                    {
                        // this network card can't be used, try the next one
                    }
                }

                var buffer = new byte[4096];
                var end = DateTime.UtcNow.AddSeconds(3.5);
                while (DateTime.UtcNow < end)
                {
                    bool any = false;
                    foreach (var socket in sockets.Where(s => s.Available > 0))
                    {
                        any = true;
                        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                        int length;
                        try { length = socket.ReceiveFrom(buffer, ref from); }
                        catch (SocketException) { continue; }
                        var line = Encoding.ASCII.GetString(buffer, 0, length).Split('\n')
                            .FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                        // Only trust an answer that points back at the device that sent it.
                        if (line != null
                            && Uri.TryCreate(line.Substring(9).Trim(), UriKind.Absolute, out var page)
                            && page.Scheme == "http"
                            && page.Host == ((IPEndPoint)from).Address.ToString()
                            && !IsPublic(((IPEndPoint)from).Address)
                            && !found.Contains(page))
                        {
                            found.Add(page);
                            end = DateTime.UtcNow.AddSeconds(0.7); // others may still be answering
                        }
                    }
                    if (!any) Thread.Sleep(30);
                }
            }
            finally
            {
                foreach (var socket in sockets) socket.Close();
            }
            return found;
        }

        private static IEnumerable<IPAddress> LocalAddresses()
        {
            var addresses = new List<IPAddress>();
            try
            {
                foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (card.OperationalStatus != OperationalStatus.Up) continue;
                    var properties = card.GetIPProperties();
                    if (!properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
                    addresses.AddRange(properties.UnicastAddresses.Select(a => a.Address)
                        .Where(a => a.AddressFamily == AddressFamily.InterNetwork));
                }
            }
            catch (Exception e)
            {
                GameBridge.DebugLog($"Couldn't list network cards: {e.Message}");
            }
            if (addresses.Count == 0) addresses.Add(IPAddress.Any);
            return addresses;
        }

        /// <summary>This computer's address for friends on the same network.</summary>
        public static string? HomeAddress()
        {
            var address = LocalAddresses().FirstOrDefault(a => !a.Equals(IPAddress.Any));
            return address?.ToString();
        }

        public static bool IsPublic(IPAddress address)
        {
            var b = address.GetAddressBytes();
            if (b.Length != 4) return false;
            return !(b[0] == 10 || b[0] == 127 || b[0] == 0
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) // shared by the internet provider
                || b[0] >= 224);
        }

        private static string Request(Uri address, string? action, string? body)
        {
            var request = WebRequest.CreateHttp(address);
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.KeepAlive = false;
            request.Timeout = 5000;
            request.ReadWriteTimeout = 5000;
            request.ServicePoint.Expect100Continue = false; // many routers don't understand it
            if (body != null)
            {
                var bytes = Encoding.UTF8.GetBytes(body);
                request.Method = "POST";
                request.ContentType = "text/xml; charset=\"utf-8\"";
                request.Headers.Add("SOAPAction", action);
                request.ContentLength = bytes.Length;
                using var stream = request.GetRequestStream();
                stream.Write(bytes, 0, bytes.Length);
            }
            using var response = request.GetResponse();
            return ReadText(response);
        }

        private static string ReadText(WebResponse response)
        {
            using var stream = response.GetResponseStream()!;
            using var memory = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > MaxReply) throw new InvalidDataException("The router's answer was too long.");
            }
            return Encoding.UTF8.GetString(memory.ToArray());
        }

        private static XmlDocument Parse(string text)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(text.Trim('\0', '\uFEFF', ' ', '\r', '\n')), settings);
            var xml = new XmlDocument { XmlResolver = null };
            xml.Load(reader);
            return xml;
        }

        private static string Text(XmlNode node, string name) =>
            node.SelectSingleNode($".//*[local-name()='{name}']")?.InnerText.Trim() ?? "";
    }
}