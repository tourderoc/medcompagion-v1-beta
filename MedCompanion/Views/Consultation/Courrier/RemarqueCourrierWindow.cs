using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MedCompanion.Views.Consultation.Courrier
{
    /// <summary>
    /// S'ouvre quand un courrier reçoit 3 étoiles ou moins (demande du médecin, 26/10/2026) :
    /// « qu'est-ce qui n'allait pas ? ». C'est la remarque qui apprend le plus à Med. Facultative :
    /// « Plus tard » garde la note sans remarque.
    /// </summary>
    public class RemarqueCourrierWindow : Window
    {
        /// <summary>La remarque saisie ; null si le médecin a passé.</summary>
        public string? Remarque { get; private set; }

        private static readonly string[] Rapides =
        {
            "Trop long", "Trop court", "Trop technique", "Pas assez précis", "Ton inadapté",
            "Erreur de fait", "Il manque quelque chose", "Hors sujet", "Mal organisé", "Formules à revoir"
        };

        public RemarqueCourrierWindow(int note, string titre, string? remarqueExistante)
        {
            Title = "Qu'est-ce qui n'allait pas ?";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xF9, 0xE7));

            var pile = new StackPanel { Margin = new Thickness(18) };
            pile.Children.Add(new TextBlock
            {
                Text = $"{new string('★', note)}{new string('☆', 5 - note)}   {titre}",
                FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0x66, 0x08))
            });
            pile.Children.Add(new TextBlock
            {
                Text = "Vos remarques apprennent à Med ce qu'il faut changer. Un clic ajoute une remarque rapide ; précisez si besoin.",
                FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 10)
            });

            var texte = new TextBox
            {
                Text = remarqueExistante ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90,
                FontSize = 12.5, Padding = new Thickness(6), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xF7, 0xDC, 0x6F))
            };

            var rapides = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var r in Rapides)
            {
                var b = new Button
                {
                    Content = r, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(9, 3, 9, 3), FontSize = 11.5,
                    Cursor = Cursors.Hand, Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB0, 0x41))
                };
                b.Click += (_, _) =>
                {
                    var t = texte.Text.TrimEnd();
                    texte.Text = t.Length == 0 ? r : $"{t.TrimEnd('.', ';')} ; {r.ToLowerInvariant()}";
                    texte.CaretIndex = texte.Text.Length;
                    texte.Focus();
                };
                rapides.Children.Add(b);
            }
            pile.Children.Add(rapides);
            pile.Children.Add(texte);

            var boutons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var plusTard = new Button { Content = "Plus tard", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            var ok = new Button
            {
                Content = "Enregistrer la remarque", Padding = new Thickness(14, 5, 14, 5), IsDefault = false,
                Background = new SolidColorBrush(Color.FromRgb(0xF3, 0x9C, 0x12)), Foreground = Brushes.White, BorderThickness = new Thickness(0)
            };
            ok.Click += (_, _) => { Remarque = texte.Text.Trim(); DialogResult = true; };
            boutons.Children.Add(plusTard);
            boutons.Children.Add(ok);
            pile.Children.Add(boutons);

            Content = pile;
            Loaded += (_, _) => { texte.Focus(); texte.CaretIndex = texte.Text.Length; };
        }
    }
}
