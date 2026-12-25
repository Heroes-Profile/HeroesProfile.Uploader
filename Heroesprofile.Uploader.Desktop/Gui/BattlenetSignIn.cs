using Newtonsoft.Json.Linq;
using NLog;
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using static Heroesprofile.Uploader.Common.Loc;

namespace Heroesprofile.Uploader.Desktop.Gui
{
    /// <summary>
    /// The overlay's optional Battle.net sign-in, as a desktop app signs in (OAuth for native apps, RFC 8252, with
    /// PKCE): opens Heroes Profile's /Uploader/SignIn in the player's browser, where the site's own Battle.net login
    /// runs, and waits on 127.0.0.1 for the browser to come back with a one-time code, which it trades for a token. The
    /// player's password never comes near the app.
    /// </summary>
    internal static class BattlenetSignIn
    {
        private static readonly Logger _log = LogManager.GetCurrentClassLogger();

        private static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(5);

        /// <summary>The token and BattleTag, or null when it didn't happen (cancelled, timed out, refused).</summary>
        public static async Task<(string Token, string BattleTag)?> RunAsync(OverlayApi api, CancellationToken stop)
        {
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(16));

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var url = $"{OverlayApi.Site}Uploader/SignIn?port={port}&challenge={challenge}&state={state}&device={Uri.EscapeDataString(Environment.MachineName)}";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(GiveUpAfter);
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(timeout.Token) ?? "";

                // GET /callback?code=...&state=... HTTP/1.1
                var target = requestLine.Split(' ').Length > 1 ? requestLine.Split(' ')[1] : "";
                var query = HttpUtility.ParseQueryString(target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "");
                var ok = query["state"] == state && !string.IsNullOrEmpty(query["code"]);

                var page = ok
                    ? T("You're signed in. You can close this tab and go back to the uploader.")
                    : T("That sign-in didn't work. Try again from the uploader's Settings.");
                var body = Encoding.UTF8.GetBytes($"<!DOCTYPE html><meta charset=\"utf-8\"><title>Heroes Profile Uploader</title><p style=\"font-family:sans-serif\">{WebUtility.HtmlEncode(page)}</p>");
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, timeout.Token);
                await stream.WriteAsync(body, timeout.Token);

                if (!ok) {
                    _log.Warn("Overlay: sign-in came back without a matching code");
                    return null;
                }
                var answer = await api.TokenAsync(query["code"], verifier, stop);
                if (answer?["token"] is not JValue token) {
                    _log.Warn("Overlay: sign-in code was refused");
                    return null;
                }
                return ((string)token, (string)answer["battletag"]);
            }
            catch (OperationCanceledException) {
                _log.Info("Overlay: sign-in cancelled or timed out");
                return null;
            }
            catch (Exception ex) {
                _log.Warn(ex, "Overlay: sign-in failed");
                return null;
            }
            finally {
                listener.Stop();
            }
        }

        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
