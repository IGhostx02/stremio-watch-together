namespace StremioWT
{
    // QR code net à toute taille : chaque module fait un nombre entier de pixels, sur un fond blanc arrondi.
    class QrBox : Control
    {
        const int Margin4 = 4; // marge blanche conseillée autour du code, en modules
        bool[,] modules;
        string link;
        public string Link
        {
            get => link;
            set { if (link == value) return; link = value; modules = value == null ? null : QrCode.Encode(value); Invalidate(); }
        }

        public QrBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (modules == null) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 8)) g.FillPath(Brushes.White, path);
            g.SmoothingMode = SmoothingMode.None;
            int count = modules.GetLength(0), side = Math.Min(Width, Height);
            // Petit QR code : on rogne la marge plutôt que de perdre un pixel par module (l'agrandissement a la marge complète).
            int scale = Math.Max(1, Math.Max(side / (count + 2 * Margin4), (side - 4) / count > 2 ? 0 : (side - 4) / count));
            int x0 = (Width - count * scale) / 2, y0 = (Height - count * scale) / 2;
            for (int r = 0; r < count; r++)
                for (int c = 0; c < count; c++)
                    if (modules[r, c]) g.FillRectangle(Brushes.Black, x0 + c * scale, y0 + r * scale, scale, scale);
        }
    }

    // QR code en grand, facile à scanner de loin, avec le lien à copier. Se referme dès qu'un téléphone s'associe.
    class RemoteForm : Form
    {
        public RemoteForm(Session session)
        {
            Text = L.T("Télécommande");
            Dialogs.Dark(this);
            ClientSize = new Size(440, 580);
            var qr = new QrBox { Location = new Point(30, 24), Size = new Size(380, 380), Link = session.RemoteUrl };
            var hint = Dialogs.Text(L.T("Scanne ce code avec l'appareil photo de ton téléphone."), Theme.Bold, Theme.Text, 24, 416, 392, 40);
            var warning = Dialogs.Text(L.T("Garde-le pour toi : ce code permet de contrôler ton Stremio jusqu'à la fin du salon."), Theme.Small, Theme.Muted, 24, 458, 392, 50);
            hint.TextAlign = warning.TextAlign = ContentAlignment.TopCenter;
            var copy = new FlatButton(L.T("Copier le lien"), primary: true, Glyph.Copy) { Location = new Point(30, 520), Size = new Size(380, 38) };
            copy.Click += (s, e) => { try { Clipboard.SetText(qr.Link); copy.Text = L.T("Lien copié ✓"); } catch { } };
            Controls.AddRange(new Control[] { qr, hint, warning, copy });

            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };

            int before = session.Phones;
            Action refresh = () => { try { if (IsHandleCreated) BeginInvoke(new Action(() => { if (session.Phones > before) Close(); else { before = session.Phones; qr.Link = session.RemoteUrl; } })); } catch { } };
            session.StateChanged += refresh;
            FormClosed += (s, e) => session.StateChanged -= refresh;
        }
    }

    // Coin droit de la carte du salon : QR code, compteur de téléphones, bouton pour les dissocier.
    partial class MainForm
    {
        const int QrSide = 98, RemoteWidth = 128;
        readonly Card statusCard = new Card(null) { Location = new Point(24, 104), Size = new Size(432, 162), Padding = new Padding(0) };
        readonly QrBox qrBox = new QrBox { Size = new Size(QrSide, QrSide), Cursor = Cursors.Hand };
        readonly Label remoteTitle = RemoteLabel(Theme.Small, Theme.Text);
        readonly Label remoteHint = RemoteLabel(new Font("Segoe UI", 7.5f), Theme.Muted);
        readonly Label remoteUnlink = RemoteLabel(new Font("Segoe UI", 7.5f), Theme.AccentHover);

        static Label RemoteLabel(Font font, Color color) => new Label
        {
            AutoSize = false, AutoEllipsis = true, Size = new Size(RemoteWidth, 16), Font = font, ForeColor = color, BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleCenter,
        };

        void BuildRemote()
        {
            int x = statusCard.Width - RemoteWidth - 6;
            qrBox.Location = new Point(x + (RemoteWidth - QrSide) / 2, 10);
            remoteTitle.Location = new Point(x, 110);
            remoteHint.Location = new Point(x, 126);
            remoteUnlink.Location = new Point(x, 141);
            remoteTitle.Text = "📱 " + L.T("Télécommande");
            remoteUnlink.Cursor = Cursors.Hand;
            qrBox.Click += (s, e) => { if (session?.RemoteUrl != null) using (var big = new RemoteForm(session)) big.ShowDialog(this); };
            new ToolTip().SetToolTip(qrBox, L.T("Scanne, ou clique pour agrandir"));
            remoteUnlink.Click += async (s, e) =>
            {
                if (session == null) return;
                remoteUnlink.Enabled = false;
                await session.UnlinkPhones();
                remoteUnlink.Enabled = true;
            };
            statusCard.Controls.AddRange(new Control[] { qrBox, remoteTitle, remoteHint, remoteUnlink });
            RefreshRemote();
        }

        void RefreshRemote()
        {
            bool on = session?.RemoteUrl != null, linked = on && session.Phones > 0;
            qrBox.Link = session?.RemoteUrl;
            qrBox.Visible = remoteTitle.Visible = remoteHint.Visible = on;
            remoteUnlink.Visible = linked;
            remoteHint.Text = !linked ? L.T("Scanne, ou clique pour agrandir")
                : session.OnlyMyPhone ? L.F("🔒 seulement le téléphone de {0}", session.Name) : L.F("{0} associé(s)", session.Phones);
            remoteUnlink.Text = (linked && session.OnlyMyPhone ? L.F("{0} associé(s)", session.Phones) + " · " : "") + L.T("Dissocier");
            // Sans QR code (hôte avec une ancienne version), la liste reprend toute la largeur.
            int width = on ? statusCard.Width - RemoteWidth - 28 : 400;
            membersList.Width = membersCaption.Width = width;
        }
    }
}
