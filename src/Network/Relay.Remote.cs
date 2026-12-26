namespace StremioWT
{
    // Télécommande sur téléphone : chaque participant peut enregistrer un jeton secret, montré en QR code.
    //   GET  /r/SALON/remote         la page de la télécommande (le jeton est après le #, il n'est donc jamais dans l'adresse demandée)
    //   POST /r/SALON/remote-link    l'appli enregistre son jeton (un nouveau jeton coupe les téléphones de l'ancien)
    //   POST /r/SALON/remote-push    l'appli envoie son état à ses téléphones
    //   POST /r/SALON/remote-poll    le téléphone attend du courrier (jeton et numéro de téléphone dans les en-têtes)
    //   POST /r/SALON/remote-send    le téléphone envoie une commande, remise uniquement à l'appli qui a créé le jeton
    // Un relay plus ancien répond 404 à remote-link : l'appli ne montre alors pas de QR code.
    partial class Relay
    {
        class PhoneLink
        {
            public string Token, Room, ClientId;
            public string OwnerPhone; // premier téléphone à avoir scanné : celui du propriétaire
            public readonly List<Client> Phones = new List<Client>();
        }

        const int MaxPhones = 10;
        const int MaxPhoneCommands = 40; // par téléphone et par 10 s
        readonly Dictionary<string, PhoneLink> links = new Dictionary<string, PhoneLink>();

        // Pas d'accès depuis d'autres sites. Rien d'extérieur dans la page, sauf des images : les GIF du chat (mêmes serveurs que
        // Chat.IsAllowedGif) et l'illustration du film (le serveur déjà utilisé pour les affiches du journal).
        const string RemoteHeaders = "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n" +
            "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src https://*.giphy.com https://media.tenor.com https://c.tenor.com https://live.metahub.space; base-uri 'none'; form-action 'none'\r\n";

        async Task HandleRemote(Stream s, string method, string room, string action, Dictionary<string, string> headers, Dictionary<string, string> query)
        {
            Task Reply(string status, string text = "", string type = "text/plain; charset=utf-8") => Respond(s, status, text, type, RemoteHeaders);

            if (action == "")
            {
                headers.TryGetValue("accept-language", out var languages);
                await (method == "GET" ? Reply("200 OK", RemotePage.Html(languages), "text/html; charset=utf-8") : Reply("405 Method Not Allowed"));
                return;
            }
            if (method != "POST") { await Reply("405 Method Not Allowed"); return; }
            var body = await ReadBody(s, headers, action == "-push" ? 65536 : 4096);
            Dictionary<string, object> msg = null;
            try { if (body != null) msg = Program.Json.Deserialize<Dictionary<string, object>>(body); } catch { }
            if (msg == null) { await Reply("400 Bad Request", "bad json"); return; }

            if (action == "-link" || action == "-push")
            {
                query.TryGetValue("id", out var id);
                await Reply(action == "-link" ? Register(room, id, msg.TryGetValue("token", out var t) ? t as string : null) : Push(room, id, body));
                return;
            }
            headers.TryGetValue("x-wt-token", out var token);
            headers.TryGetValue("x-wt-phone", out var phone);
            if (token == null || phone == null || !Regex.IsMatch(phone, "^[A-Za-z0-9]{16,64}$")) { await Reply("400 Bad Request", "bad phone"); return; }
            if (action == "-send") { await Reply(Command(room, token, phone, msg)); return; }

            var (status, mail) = await PhonePoll(room, token, phone, msg);
            await Reply(status, mail, "application/json; charset=utf-8");
        }

        Client Member(string room, string id) => rooms.TryGetValue(room, out var list) ? list.FirstOrDefault(c => c.Id == id) : null;
        PhoneLink LinkFor(string room, string token) => links.TryGetValue(token, out var link) && link.Room == room ? link : null;

        string Register(string room, string id, string token)
        {
            if (token == null || !Regex.IsMatch(token, "^[A-Za-z0-9_-]{22,64}$")) return "400 Bad Request";
            lock (gate)
            {
                if (Member(room, id) == null) return "403 Forbidden";
                if (links.TryGetValue(token, out var known))
                {
                    if (known.Room != room || known.ClientId != id) return "409 Conflict";
                    TellPhones(known); // reconnexion de l'appli : même jeton, ses téléphones restent associés
                    return "204 No Content";
                }
                foreach (var old in links.Values.Where(l => l.Room == room && l.ClientId == id).ToList())
                {
                    links.Remove(old.Token);
                    foreach (var p in old.Phones) p.Waiter?.TrySetResult(true);
                }
                links[token] = new PhoneLink { Token = token, Room = room, ClientId = id };
                return "204 No Content";
            }
        }

        string Push(string room, string id, string json)
        {
            lock (gate)
            {
                var link = Member(room, id) == null ? null : links.Values.FirstOrDefault(l => l.Room == room && l.ClientId == id);
                if (link == null) return "403 Forbidden";
                foreach (var p in link.Phones) Deliver(p, json);
                return "204 No Content";
            }
        }

        static string PhoneName(Dictionary<string, object> msg)
        {
            var name = Regex.Replace(msg.TryGetValue("name", out var n) ? n as string ?? "" : "", @"[\p{C}\s]+", " ").Trim();
            return name.Length > 24 ? name.Substring(0, 24).Trim() : name;
        }

        async Task<(string status, string mail)> PhonePoll(string room, string token, string phone, Dictionary<string, object> msg)
        {
            PhoneLink link;
            Client c;
            TaskCompletionSource<bool> waiter = null;
            lock (gate)
            {
                link = LinkFor(room, token);
                if (link == null) return ("403 Forbidden", "unlinked");
                if (link.OwnerPhone == null) link.OwnerPhone = phone;
                bool owner = link.OwnerPhone == phone;
                var name = owner ? "" : PhoneName(msg);
                var host = Member(room, link.ClientId)?.Name ?? "";
                // Les téléphones suivants donnent d'abord un nom ; sans nom, ils ne sont pas encore associés.
                if (!owner && name.Length == 0) return ("200 OK", "[" + You(false, host) + "]");
                c = link.Phones.FirstOrDefault(p => p.Id == phone);
                bool hello = msg.TryGetValue("hello", out var h) && h is bool hb && hb;
                if (c == null || hello)
                {
                    if (c == null)
                    {
                        if (link.Phones.Count >= MaxPhones) return ("403 Forbidden", "full");
                        link.Phones.Add(c = new Client { Id = phone });
                    }
                    // Page ouverte ou rechargée : on repart de zéro, l'appli renvoie tout.
                    c.Queue.Clear();
                    c.Queue.Add(You(owner, host));
                    TellPhones(link);
                }
                c.Name = name;
                c.LastSeen = DateTime.UtcNow;
                c.Waiter?.TrySetResult(true);
                c.Waiter = null;
                if (c.Queue.Count == 0)
                {
                    waiter = c.Waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    c.Polling = true;
                }
            }
            var mail = await Collect(c, waiter);
            lock (gate) if (LinkFor(room, token) != link) return ("403 Forbidden", "unlinked");
            return ("200 OK", mail);
        }

        static string You(bool owner, string host) =>
            Program.Json.Serialize(new Dictionary<string, object> { ["type"] = "you", ["owner"] = owner, ["host"] = host });

        string Command(string room, string token, string phone, Dictionary<string, object> msg)
        {
            lock (gate)
            {
                var link = LinkFor(room, token);
                if (link == null) return "403 Forbidden";
                var c = link.Phones.FirstOrDefault(p => p.Id == phone);
                var member = Member(room, link.ClientId);
                if (c == null || member == null) return "409 Conflict";
                var now = DateTime.UtcNow;
                while (c.ChatTimes.Count > 0 && (now - c.ChatTimes.Peek()).TotalSeconds > 10) c.ChatTimes.Dequeue();
                if (c.ChatTimes.Count >= MaxPhoneCommands) return "429 Too Many Requests";
                c.ChatTimes.Enqueue(now);
                // Le jeton prouve à l'appli que la commande vient bien de sa télécommande, pas d'un autre participant.
                Deliver(member, Program.Json.Serialize(new Dictionary<string, object>
                {
                    ["type"] = "remote-command", ["token"] = token, ["owner"] = link.OwnerPhone == phone, ["name"] = c.Name, ["command"] = msg,
                }));
                return "204 No Content";
            }
        }

        // Prévient l'appli que ses téléphones ont changé : elle met à jour son compteur et leur renvoie tout son état.
        void TellPhones(PhoneLink link)
        {
            var member = Member(link.Room, link.ClientId);
            if (member != null) Deliver(member, Program.Json.Serialize(new Dictionary<string, object> { ["type"] = "remote-phones", ["token"] = link.Token, ["count"] = link.Phones.Count }));
        }

        void ReapPhones()
        {
            lock (gate)
                foreach (var link in links.Values)
                    if (link.Phones.RemoveAll(p => !p.Polling && DateTime.UtcNow - p.LastSeen > GoneAfter) > 0) TellPhones(link);
        }
    }
}
