using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace StremioWT
{
    // QR code net à toute taille : chaque module fait un nombre entier de pixels, sur un fond blanc arrondi.
    class QrBox : Control
    {
        bool[,] modules;
        string link;
        public string Link
        {
            get => link;
            set { if (link == value) return; link = value; modules = value == null ? null : QrCode.Encode(value); InvalidateVisual(); }
        }

        public override void Render(DrawingContext g)
        {
            if (modules == null) return;
            g.DrawRectangle(Brushes.White, null, new Rect(Bounds.Size), 8, 8);
            double screen = VisualRoot?.RenderScaling ?? 1; // un module = un nombre entier de pixels de l'écran, même à 125 %
            int count = modules.GetLength(0), side = (int)(Bounds.Width * screen);
            // Petit QR code : on rogne la marge plutôt que de perdre un pixel par module (l'agrandissement a la marge complète).
            int pixels = Math.Max(1, Math.Max(side / (count + 8), (side - 4) / count > 2 ? 0 : (side - 4) / count));
            double scale = pixels / screen, start = Math.Floor((side - count * pixels) / 2.0) / screen;
            using (g.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
                for (int r = 0; r < count; r++)
                    for (int c = 0; c < count; c++)
                        if (modules[r, c]) g.FillRectangle(Brushes.Black, new Rect(start + c * scale, start + r * scale, scale, scale));
        }
    }

    // QR code en grand, facile à scanner de loin, avec le lien à copier. Se referme dès qu'un téléphone s'associe.
    class RemoteWindow : Window
    {
        public RemoteWindow(Session session)
        {
            Title = L.T("Télécommande");
            Width = 440; SizeToContent = SizeToContent.Height; CanResize = false;
            Background = Palette.Brush(Palette.Background);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var qr = new QrBox { Width = 380, Height = 380, Link = session.RemoteUrl };
            var hint = new TextBlock { Text = L.T("Scanne ce code avec l'appareil photo de ton téléphone."), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Palette.Brush(Palette.Text) };
            var warning = MainWindow.Muted(L.T("Garde-le pour toi : ce code permet de contrôler ton Stremio jusqu'à la fin du salon."));
            warning.TextAlignment = TextAlignment.Center;
            var copy = MainWindow.Primary(L.T("Copier le lien"), "copy");
            copy.Click += async (s, e) => { await Clipboard.SetTextAsync(qr.Link); copy.Content = L.T("Lien copié ✓"); };
            Content = new StackPanel { Margin = new Thickness(24), Spacing = 14, Children = { qr, hint, warning, copy } };

            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };

            int before = session.Phones;
            Action refresh = () => Dispatcher.UIThread.Post(() => { if (session.Phones > before) Close(); else { before = session.Phones; qr.Link = session.RemoteUrl; } });
            session.StateChanged += refresh;
            Closed += (s, e) => session.StateChanged -= refresh;
        }
    }

    // Coin droit de la carte du salon : QR code, compteur de téléphones, bouton pour les dissocier.
    partial class MainWindow
    {
        readonly QrBox qrBox = new QrBox { Width = 98, Height = 98, Cursor = new Cursor(StandardCursorType.Hand), HorizontalAlignment = HorizontalAlignment.Center };
        readonly TextBlock remoteHint = Small(Palette.Muted), remoteUnlink = Small(Palette.AccentHover);
        StackPanel remotePanel;

        static TextBlock Small(Color color) => new TextBlock { FontSize = 10.5, Foreground = Palette.Brush(color), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };

        Control WithRemote(params Control[] room)
        {
            var left = new StackPanel { Spacing = 10 };
            foreach (var c in room) left.Children.Add(c);
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            title.Children.Add(Icons.Make("phone", 13, Palette.Brush(Palette.Accent)));
            title.Children.Add(new TextBlock { Text = L.T("Télécommande"), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Brush(Palette.Text) });
            remotePanel = new StackPanel { Width = 130, Spacing = 2, Margin = new Thickness(10, 0, 0, 0), IsVisible = false, Children = { qrBox, title, remoteHint, remoteUnlink } };

            ToolTip.SetTip(qrBox, L.T("Scanne, ou clique pour agrandir"));
            qrBox.PointerPressed += async (s, e) => { if (session?.RemoteUrl != null) await new RemoteWindow(session).ShowDialog(this); };
            remoteUnlink.Text = L.T("Dissocier");
            remoteUnlink.Cursor = new Cursor(StandardCursorType.Hand);
            remoteUnlink.PointerPressed += async (s, e) => { remoteUnlink.IsEnabled = false; await session.UnlinkPhones(); remoteUnlink.IsEnabled = true; };

            var row = new DockPanel();
            DockPanel.SetDock(remotePanel, Dock.Right);
            row.Children.Add(remotePanel);
            row.Children.Add(left);
            return row;
        }

        void RefreshRemote()
        {
            // Pas de QR code si l'hôte a une version sans télécommande.
            remotePanel.IsVisible = session.RemoteUrl != null;
            if (session.RemoteUrl == null) return;
            qrBox.Link = session.RemoteUrl;
            bool linked = session.Phones > 0;
            remoteUnlink.IsVisible = linked;
            remoteHint.Text = !linked ? L.T("Scanne, ou clique pour agrandir")
                : L.F("{0} associé(s)", session.Phones) + (session.OnlyMyPhone ? "\n" + L.F("🔒 seulement le téléphone de {0}", session.Name) : "");
        }
    }
}
