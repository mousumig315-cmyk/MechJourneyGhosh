using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MechJourney
{
    internal static class Program
    {
        private const int MaxRequestBytes = 28 * 1024 * 1024;
        public static int ListeningPort { get; private set; }
        public static List<string> LanUrls { get; private set; }

        private static readonly Dictionary<string, string> MimeTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".html", "text/html; charset=utf-8" },
            { ".css",  "text/css; charset=utf-8" },
            { ".js",   "application/javascript; charset=utf-8" },
            { ".json", "application/json; charset=utf-8" },
            { ".jpg",  "image/jpeg" },
            { ".jpeg", "image/jpeg" },
            { ".png",  "image/png" },
            { ".svg",  "image/svg+xml" },
            { ".webp", "image/webp" },
            { ".ico",  "image/x-icon" },
            { ".pdf",  "application/pdf" },
            { ".woff2","font/woff2" },
            { ".woff", "font/woff" }
        };

        private static string _publicDir;
        private static Handlers _handlers;

        private static void Main(string[] args)
        {
            int port = 8080;
            string envPort = Environment.GetEnvironmentVariable("PORT");
            if (string.IsNullOrWhiteSpace(envPort))
                envPort = Environment.GetEnvironmentVariable("MECHJOURNEY_PORT");
            if (!string.IsNullOrWhiteSpace(envPort))
                int.TryParse(envPort, out port);
            if (args.Length > 0)
                int.TryParse(args[0], out port);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string rootDir = File.Exists(Path.Combine(baseDir, "public", "index.html"))
                ? baseDir
                : Path.GetFullPath(Path.Combine(baseDir, ".."));

            _publicDir = Path.Combine(rootDir, "public");
            string dataDir = Environment.GetEnvironmentVariable("MECHJOURNEY_DATA_DIR");
            if (string.IsNullOrWhiteSpace(dataDir))
                dataDir = Path.Combine(rootDir, "data");
            string uploadsDir = Environment.GetEnvironmentVariable("MECHJOURNEY_UPLOADS_DIR");
            if (string.IsNullOrWhiteSpace(uploadsDir))
                uploadsDir = Path.Combine(rootDir, "uploads");

            var db = new Database(dataDir, uploadsDir);
            _handlers = new Handlers(db);
            ListeningPort = port;
            LanUrls = DiscoverLanUrls(port);

            TcpListener ipv4Listener;
            bool boundAny = false;
            try
            {
                ipv4Listener = new TcpListener(IPAddress.Any, port);
                ipv4Listener.Start();
                boundAny = true;
            }
            catch
            {
                ipv4Listener = new TcpListener(IPAddress.Loopback, port);
                ipv4Listener.Start();
            }

            TcpListener ipv6Listener = null;
            try
            {
                ipv6Listener = new TcpListener(IPAddress.IPv6Loopback, port);
                ipv6Listener.Start();
            }
            catch
            {
                ipv6Listener = null;
            }

            Console.WriteLine("=================================================");
            Console.WriteLine("  MechJourney Server Running");
            Console.WriteLine("  Laptop:   http://localhost:" + port + "/");
            if (boundAny && LanUrls.Count > 0)
            {
                foreach (string url in LanUrls)
                {
                    Console.WriteLine("  Mobile:   " + url + "  (Same Wi-Fi)");
                }
            }
            Console.WriteLine("  Public:   " + _publicDir);
            Console.WriteLine("  Database: " + dataDir);
            Console.WriteLine("  Uploads:  " + uploadsDir);
            Console.WriteLine("=================================================");

            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
                try { ipv4Listener.Stop(); } catch { }
                try { if (ipv6Listener != null) ipv6Listener.Stop(); } catch { }
            };

            if (ipv6Listener != null)
            {
                var v6 = ipv6Listener;
                ThreadPool.QueueUserWorkItem(_ => AcceptLoop(v6, cts.Token));
            }
            AcceptLoop(ipv4Listener, cts.Token);
        }

        private static void AcceptLoop(TcpListener listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                }
                catch (SocketException)
                {
                    if (token.IsCancellationRequested) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[Listener Error] " + ex.Message);
                }
            }
        }

        private static void HandleClient(TcpClient client)
        {
            using (client)
            {
                client.ReceiveTimeout = 30000;
                client.SendTimeout = 30000;
                try
                {
                    using (NetworkStream stream = client.GetStream())
                    {
                        AppContext ctx = MiniHttp.ReadRequest(stream, MaxRequestBytes);
                        if (ctx == null) return;

                        ctx.Response.AddHeader("X-Content-Type-Options", "nosniff");
                        ctx.Response.AddHeader("X-Frame-Options", "SAMEORIGIN");
                        ctx.Response.AddHeader("Referrer-Policy", "strict-origin-when-cross-origin");

                        if (!_handlers.TryHandleApi(ctx))
                        {
                            ServeStatic(ctx);
                        }

                        MiniHttp.WriteResponse(stream, ctx.Response);
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[Client Error] " + ex.Message);
                }
            }
        }

        private static void ServeStatic(AppContext ctx)
        {
            string reqPath = ctx.Request.Path;
            if (string.IsNullOrEmpty(reqPath) || reqPath == "/")
                reqPath = "/index.html";

            string relPath = reqPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string fullPublic = Path.GetFullPath(_publicDir);
            string targetPath = Path.GetFullPath(Path.Combine(fullPublic, relPath));

            if (!targetPath.StartsWith(fullPublic, StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 403;
                ctx.Response.WriteBytes(Encoding.UTF8.GetBytes("Forbidden"));
                return;
            }

            if (!File.Exists(targetPath))
            {
                if (!Path.HasExtension(reqPath))
                {
                    targetPath = Path.Combine(fullPublic, "index.html");
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.ContentType = "text/plain; charset=utf-8";
                    ctx.Response.WriteBytes(Encoding.UTF8.GetBytes("404 Not Found"));
                    return;
                }
            }

            string ext = Path.GetExtension(targetPath);
            string mime;
            if (!MimeTypes.TryGetValue(ext, out mime))
                mime = "application/octet-stream";

            byte[] bytes = File.ReadAllBytes(targetPath);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = mime;
            if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase))
                ctx.Response.AddHeader("Cache-Control", "no-cache");
            else
                ctx.Response.AddHeader("Cache-Control", "public, max-age=3600");

            ctx.Response.WriteBytes(bytes);
        }

        private static List<string> DiscoverLanUrls(int port)
        {
            var urls = new List<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation addr in props.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                        {
                            string ip = addr.Address.ToString();
                            if (!ip.StartsWith("169.254."))
                            {
                                string u = "http://" + ip + ":" + port + "/";
                                if (!urls.Contains(u)) urls.Add(u);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore network interface inspection issues in restricted sandboxes
            }
            return urls;
        }
    }
}
