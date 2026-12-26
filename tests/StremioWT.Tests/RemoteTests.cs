using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace StremioWT.Tests
{
    // Télécommande sur téléphone, à travers un relay réel.
    public class RemoteTests : IDisposable
    {
        const string Token = "abcdefghijklmnopqrstuv", OtherToken = "ABCDEFGHIJKLMNOPQRSTUV";
        const string Phone1 = "11111111111111111111", Phone2 = "22222222222222222222";
        readonly Relay relay = new Relay { HostId = "host" };
        readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        readonly string room;

        public RemoteTests() => room = $"http://127.0.0.1:{relay.Start(0, lan: false)}/r/TEST01";
        public void Dispose() => http.Dispose();

        Task<string> Mail(string id) => http.GetStringAsync($"{room}/poll?id={id}&name={id}&v={Program.ProtocolVersion}");
        async Task<HttpStatusCode> App(string action, string id, string json) =>
            (await http.PostAsync($"{room}/remote-{action}?id={id}", new StringContent(json, Encoding.UTF8, "application/json"))).StatusCode;
        Task<HttpStatusCode> Link(string id, string token) => App("link", id, "{\"token\":\"" + token + "\"}");

        async Task<(HttpStatusCode status, string body)> FromPhone(string action, string token, string phone, string json)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{room}/remote-{action}") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            req.Headers.Add("X-WT-Token", token);
            req.Headers.Add("X-WT-Phone", phone);
            var res = await http.SendAsync(req);
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        }
        Task<(HttpStatusCode status, string body)> Hello(string phone, string name = "", string token = Token) =>
            FromPhone("poll", token, phone, "{\"hello\":true,\"name\":\"" + name + "\"}");

        // Un hôte et un invité ; la télécommande est celle de l'invité.
        async Task Setup()
        {
            await Mail("host"); await Mail("guest"); await Mail("host");
            Assert.Equal(HttpStatusCode.NoContent, await Link("guest", Token));
        }

        [Fact]
        public async Task CommandsReachOnlyTheOwnerOfTheToken()
        {
            await Setup();
            Assert.Contains("\"owner\":true", (await Hello(Phone1)).body);
            Assert.Equal(HttpStatusCode.NoContent, (await FromPhone("send", Token, Phone1, "{\"type\":\"pause\"}")).status);
            var mail = await Mail("guest");
            Assert.Contains("remote-command", mail);
            Assert.Contains("\"pause\"", mail);
            var others = Mail("host");
            Assert.NotSame(others, await Task.WhenAny(others, Task.Delay(500))); // rien pour l'hôte
        }

        [Fact]
        public async Task SecondPhoneNeedsANameAndIsNotTheOwner()
        {
            await Setup();
            await Hello(Phone1);
            Assert.Contains("\"owner\":false", (await Hello(Phone2)).body);
            Assert.Equal(HttpStatusCode.Conflict, (await FromPhone("send", Token, Phone2, "{\"type\":\"play\"}")).status); // pas encore de nom
            await Hello(Phone2, "Sam");
            Assert.Equal(HttpStatusCode.NoContent, (await FromPhone("send", Token, Phone2, "{\"type\":\"play\"}")).status);
            var mail = await Mail("guest");
            Assert.Contains("\"owner\":false", mail);
            Assert.Contains("\"name\":\"Sam\"", mail);
        }

        [Fact]
        public async Task UnlinkingCutsEveryPhoneAtOnce()
        {
            await Setup();
            await Hello(Phone1);
            var waiting = FromPhone("poll", Token, Phone1, "{}");
            await Task.Delay(200);
            Assert.Equal(HttpStatusCode.NoContent, await Link("guest", OtherToken));
            Assert.Same(waiting, await Task.WhenAny(waiting, Task.Delay(3000)));
            Assert.Equal(HttpStatusCode.Forbidden, (await waiting).status);
            Assert.Equal(HttpStatusCode.Forbidden, (await FromPhone("send", Token, Phone1, "{\"type\":\"play\"}")).status);
            Assert.Contains("\"owner\":true", (await Hello(Phone2, token: OtherToken)).body); // nouveau QR code, nouveau propriétaire
        }

        [Fact]
        public async Task PushesReachOnlyMyPhones()
        {
            await Setup();
            await Link("host", OtherToken);
            await Hello(Phone1);
            await Hello(Phone2, token: OtherToken);
            Assert.Equal(HttpStatusCode.NoContent, await App("push", "guest", "{\"type\":\"state\"}"));
            Assert.Equal("[{\"type\":\"state\"}]", (await FromPhone("poll", Token, Phone1, "{}")).body);
            var other = FromPhone("poll", OtherToken, Phone2, "{}");
            Assert.NotSame(other, await Task.WhenAny(other, Task.Delay(500)));
        }

        [Fact]
        public async Task RefusesStrangers()
        {
            await Setup();
            Assert.Equal(HttpStatusCode.Forbidden, await Link("stranger", OtherToken));
            Assert.Equal(HttpStatusCode.Forbidden, await App("push", "stranger", "{\"type\":\"state\"}"));
            Assert.Equal(HttpStatusCode.Conflict, await Link("host", Token)); // jeton d'un autre
            Assert.Equal(HttpStatusCode.Forbidden, (await Hello(Phone1, token: OtherToken)).status);
        }

        [Fact]
        public async Task SameTokenAgainKeepsPhonesLinked()
        {
            await Setup();
            await Hello(Phone1);
            Assert.Equal(HttpStatusCode.NoContent, await Link("guest", Token));
            Assert.Equal(HttpStatusCode.NoContent, (await FromPhone("send", Token, Phone1, "{\"type\":\"play\"}")).status);
        }

        [Fact]
        public async Task LimitsCommandsPerPhone()
        {
            await Setup();
            await Hello(Phone1);
            HttpStatusCode last = 0;
            foreach (var i in Enumerable.Range(1, 41)) last = (await FromPhone("send", Token, Phone1, "{\"type\":\"play\"}")).status;
            Assert.Equal((HttpStatusCode)429, last);
        }

        [Fact]
        public async Task PageIsSelfContainedAndFollowsThePhoneLanguage()
        {
            var req = new HttpRequestMessage(HttpMethod.Get, room + "/remote");
            req.Headers.Add("Accept-Language", "xx,de-AT;q=0.9,en;q=0.5");
            var res = await http.SendAsync(req);
            var html = await res.Content.ReadAsStringAsync();
            Assert.Contains("lang=\"de\"", html);
            Assert.DoesNotContain("__WT_", html);
            Assert.DoesNotContain("http://", html);
            Assert.DoesNotContain("src=\"", html); // ni script, ni police, ni image chargés d'ailleurs par la page elle-même
            var policy = res.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("default-src 'none'", policy);
            Assert.Contains("connect-src 'self'", policy);
            Assert.False(res.Headers.Contains("Access-Control-Allow-Origin"));
        }

        [Fact]
        public void PageTextsAreAllTranslated()
        {
            var texts = (string[])typeof(RemotePage).GetField("Texts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            var french = L.In("fr", texts);
            Assert.All(L.Languages, l => Assert.Equal(french.Keys, L.In(l.Code, texts).Keys));
            Assert.NotEqual("Télécommande", L.In("en", texts)["Télécommande"]);
            Assert.All(texts, t => Assert.True(L.In("en", texts)[t] != t || t == "Volume" || t == "Message…" || t == "Chat", "pas traduit : " + t));
        }

        [Theory]
        [InlineData(null, "iGhost")]
        [InlineData("", "iGhost 📱")]
        [InlineData("Sam", "iGhost · 📱 Sam")]
        [InlineData("  Sam\n\u202E ", "iGhost · 📱 Sam")]
        public void NamesChatAuthors(string phone, string expected) => Assert.Equal(expected, Chat.FromPhone("iGhost", phone));

        [Fact]
        public void QrCodeMatchesTheStandard()
        {
            var qr = QrCode.Encode("https://example.trycloudflare.com/r/ABC123/remote#t=" + Token);
            int size = qr.GetLength(0);
            Assert.Equal(37, size); // version 5
            // Les trois repères des coins, et le module toujours noir à côté de celui du bas.
            foreach (var (r, c) in new[] { (0, 0), (0, size - 7), (size - 7, 0) })
                for (int i = 0; i < 49; i++)
                {
                    int ring = Math.Max(Math.Abs(i / 7 - 3), Math.Abs(i % 7 - 3));
                    Assert.Equal(ring != 2, qr[r + i / 7, c + i % 7]);
                }
            Assert.True(qr[size - 8, 8]);
            Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('x', 400)));
        }
    }
}
