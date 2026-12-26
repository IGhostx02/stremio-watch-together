namespace StremioWT
{
    // Télécommande sur téléphone : le QR code ouvre une page qui parle à cette appli à travers le relay du salon.
    // Tout ce qui vient d'un téléphone est exécuté ici, comme si son propriétaire l'avait fait sur son PC.
    partial class Session
    {
        const int MaxPhoneChat = 30;
        const int PhoneHeartbeatMs = 10000;

        // Adresse du salon vue d'un téléphone (chez l'hôte, « server » est l'adresse locale du relay).
        public string PublicServer { get; set; }
        public int Phones { get; private set; }
        public bool OnlyMyPhone { get; private set; }
        // null tant que le salon n'est pas rejoint, ou si l'hôte a une version sans télécommande.
        public string RemoteUrl => remoteToken == null ? null : $"{PublicServer ?? server}/r/{room}/remote#t={remoteToken}";

        volatile string remoteToken;
        readonly List<Dictionary<string, object>> phoneChat = new List<Dictionary<string, object>>();
        readonly SemaphoreSlim phonePush = new SemaphoreSlim(1, 1);
        int phoneLoop;
        string sentState, sentTracks;
        double sentTime;
        DateTime sentAt;

        static string NewToken()
        {
            var bytes = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        async Task<bool> PostRemote(string action, Dictionary<string, object> msg)
        {
            try
            {
                using (var cts = new CancellationTokenSource(15000))
                using (var content = new StringContent(Program.Json.Serialize(msg), Encoding.UTF8, "application/json"))
                using (var res = await Program.Http.PostAsync($"{server}/r/{room}/remote-{action}?id={clientId}", content, cts.Token))
                {
                    if (!res.IsSuccessStatusCode) Program.Log($"télécommande {action} : HTTP {(int)res.StatusCode}");
                    return res.IsSuccessStatusCode;
                }
            }
            catch (Exception e) { Program.Log($"télécommande {action} : " + e.Message); return false; }
        }

        async Task LinkRemote()
        {
            var token = remoteToken ?? NewToken();
            if (!await PostRemote("link", new Dictionary<string, object> { ["token"] = token })) return;
            remoteToken = token;
            StateChanged?.Invoke();
        }

        // Coupe tous les téléphones : l'ancien jeton ne vaut plus rien, le QR code change.
        public async Task<bool> UnlinkPhones()
        {
            var token = NewToken();
            if (!await PostRemote("link", new Dictionary<string, object> { ["token"] = token })) return false;
            remoteToken = token;
            Phones = 0;
            OnlyMyPhone = false;
            Program.Log("télécommande : téléphones dissociés");
            StateChanged?.Invoke();
            return true;
        }

        void OnRemote(string type, Dictionary<string, object> msg)
        {
            // Sans notre jeton, le message ne vient pas de notre télécommande (un autre participant peut écrire n'importe quoi).
            if (remoteToken == null || !msg.TryGetValue("token", out var t) || t as string != remoteToken) return;
            if (type == "remote-phones")
            {
                Phones = Convert.ToInt32(msg["count"]);
                StateChanged?.Invoke();
                _ = WelcomePhones();
                return;
            }
            if (type == "remote-command" && msg["command"] is Dictionary<string, object> command)
                OnPhoneCommand(command, msg["owner"] is bool o && o, msg["name"] as string ?? "");
        }

        void OnPhoneCommand(Dictionary<string, object> command, bool owner, string phoneName)
        {
            var type = command.TryGetValue("type", out var t) ? t as string : null;
            if (type == "chat")
            {
                // Un GIF choisi dans la liste, ou un lien Giphy collé dans le message.
                var text = command.TryGetValue("text", out var ct) ? ct as string ?? "" : "";
                var gif = (command.TryGetValue("gif", out var cg) ? cg as string : null) ?? Chat.GifFromLink(text);
                if (!SendChat(gif != null ? "" : text, gif, owner ? "" : phoneName))
                    _ = PostRemote("push", new Dictionary<string, object> { ["type"] = "slow-down" });
                return;
            }
            if (type == "gif-search")
            {
                // Comme dans Stremio, c'est l'appli qui cherche. Chaque téléphone reconnaît sa réponse à son numéro.
                _ = Task.Run(async () =>
                {
                    using (var cts = new CancellationTokenSource(10000))
                    {
                        var reply = await FindGifs(command, cts.Token) ?? new Dictionary<string, object> { ["type"] = "gifs", ["id"] = command["id"], ["error"] = true };
                        await PostRemote("push", reply);
                    }
                });
                return;
            }
            if (type == "lock")
            {
                if (!owner) return;
                OnlyMyPhone = command.TryGetValue("on", out var on) && on is bool b && b;
                Program.Log("télécommande : " + (OnlyMyPhone ? "seul le téléphone du propriétaire contrôle" : "tous les téléphones contrôlent"));
                StateChanged?.Invoke();
                _ = PushPhones(true);
                return;
            }
            if (!owner && OnlyMyPhone) return;
            if (!new[] { "play", "pause", "seek", "skip-intro", "volume", "subtitles", "audio" }.Contains(type)) return;
            Program.Log("télécommande : " + type);
            ToPage(new Dictionary<string, object> { ["type"] = "remote", ["command"] = command });
            _ = Task.Delay(300).ContinueWith(_ => PushPhones(true));
        }

        // Un téléphone vient d'arriver : derniers messages du chat, puis l'état du lecteur, suivi ensuite chaque seconde.
        async Task WelcomePhones()
        {
            if (Phones == 0) return;
            List<Dictionary<string, object>> history;
            lock (phoneChat) history = phoneChat.ToList();
            await PostRemote("push", new Dictionary<string, object> { ["type"] = "history", ["messages"] = history });
            sentTracks = null;
            await PushPhones(true);
            if (Interlocked.Exchange(ref phoneLoop, 1) == 1) return;
            try { while (Phones > 0) { await Task.Delay(1000); await PushPhones(false); } }
            finally { phoneLoop = 0; }
            if (Phones > 0) _ = WelcomePhones(); // un téléphone est arrivé juste au moment où le suivi s'arrêtait
        }

        void ChatToPhones(ChatMessage msg)
        {
            var line = new Dictionary<string, object> { ["from"] = msg.From, ["mine"] = msg.Mine, ["system"] = msg.System, ["text"] = msg.Text, ["gif"] = msg.Gif };
            lock (phoneChat)
            {
                phoneChat.Add(line);
                if (phoneChat.Count > MaxPhoneChat) phoneChat.RemoveAt(0);
            }
            if (Phones > 0) _ = PostRemote("push", new Dictionary<string, object> { ["type"] = "chat", ["message"] = line });
        }

        // N'envoie que ce qui change : le téléphone fait avancer lui-même la position entre deux envois.
        async Task PushPhones(bool force)
        {
            if (Phones == 0) return;
            await phonePush.WaitAsync();
            try
            {
                Dictionary<string, object> player = null;
                try { if (cdp != null && !StremioDown) player = await cdp.Eval("window.__wt && window.__wt.remoteState()") as Dictionary<string, object>; }
                catch { }
                object tracks = null;
                double time = 0;
                if (player != null)
                {
                    tracks = player["tracks"];
                    player.Remove("tracks");
                    time = Convert.ToDouble(player["time"]);
                    player.Remove("time");
                }
                var state = new Dictionary<string, object>
                {
                    ["type"] = "state", ["player"] = player, ["locked"] = OnlyMyPhone, ["admin"] = adminOn && !isHost,
                };
                var tracksJson = Program.Json.Serialize(tracks);
                if (tracks != null && tracksJson != sentTracks && await PostRemote("push", new Dictionary<string, object> { ["type"] = "tracks", ["tracks"] = tracks }))
                    sentTracks = tracksJson;

                var json = Program.Json.Serialize(state);
                double elapsed = (DateTime.UtcNow - sentAt).TotalMilliseconds;
                bool paused = player == null || player["paused"] is bool p && p;
                bool moved = Math.Abs(sentTime + (paused ? 0 : elapsed) - time) > 1500;
                if (!force && json == sentState && !moved && elapsed < PhoneHeartbeatMs) return;
                if (player != null) player["time"] = time;
                if (!await PostRemote("push", state)) return;
                sentState = json; sentTime = time; sentAt = DateTime.UtcNow;
            }
            catch (Exception e) { Program.Log("télécommande : " + e.Message); }
            finally { phonePush.Release(); }
        }
    }
}
