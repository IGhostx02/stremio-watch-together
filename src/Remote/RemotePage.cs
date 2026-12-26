namespace StremioWT
{
    // Page de la télécommande (remote.html, dans l'exe), dans la langue du téléphone.
    static class RemotePage
    {
        static readonly string[] Texts =
        {
            "Télécommande", "Comment t'appelles-tu ?", "Ton pseudo", "Continuer", "Commandes verrouillées par {0}", "Seul mon téléphone contrôle",
            "Mode hébergeur admin : seul l'hôte contrôle la lecture", "Volume", "Sous-titres", "Piste audio", "Désactivés", "Passer l'intro", "Aucune vidéo en cours sur Stremio",
            "Sauts en avant et en arrière", "{0} secondes", "Téléphone dissocié : scanne le nouveau QR code.", "Connexion perdue, reconnexion…",
            "Pas si vite ! Réessaie dans un instant.", "Trop de téléphones associés.", "Message…", "Envoyer", "Paramètres", "Chat", "toi", "Lecture / pause", "Position de lecture", "Fermer", "Choisis une vidéo sur le PC : elle apparaîtra ici.",
            "Rechercher un GIF", "Recherche…", "Aucun GIF trouvé.", "Recherche de GIF impossible pour le moment.",
        };

        static string template;

        public static string Html(string acceptLanguage)
        {
            if (template == null)
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("remote.html"))
                using (var r = new StreamReader(s, Encoding.UTF8)) template = r.ReadToEnd();
            var lang = L.Best(acceptLanguage);
            return template.Replace("__WT_LANG__", lang).Replace("__WT_DIR__", lang == "ar" ? "rtl" : "ltr")
                .Replace("__WT_I18N__", Program.Json.Serialize(L.In(lang, Texts)));
        }
    }
}
