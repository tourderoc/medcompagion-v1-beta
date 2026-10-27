using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MedCompanion.Models;
using MedCompanion.Services;
using MedCompanion.Services.LLM;

namespace MedCompanion.Views.Consultation
{
    /// <summary>
    /// Un document importé ou scanné dont le texte ne s'extrait pas (PDF scanné, photo, feuille
    /// écrite par les parents) : plutôt qu'un échec, deux voies (demande du médecin, 27/10/2026) —
    /// le lire avec le modèle de vision, même partiellement, ou le ranger tel quel dans le dossier.
    /// </summary>
    public class DocumentIllisibleWindow : Window
    {
        public DocumentService.ChoixIllisible Choix { get; private set; } = DocumentService.ChoixIllisible.Annuler;
        public string Categorie { get; private set; } = DocumentCategories.Autres;

        public DocumentIllisibleWindow(string nomFichier)
        {
            Title = "Texte illisible";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA));

            var pile = new StackPanel { Margin = new Thickness(20) };
            pile.Children.Add(new TextBlock
            {
                Text = $"« {nomFichier} » n'a pas de texte lisible directement : document scanné, photo, ou écrit à la main.",
                TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x2C, 0x3E, 0x50))
            });

            // 1. La vision
            var modele = LlamaCppProfiles.VisionProfile.ShortName;
            var vision = new Button
            {
                Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 16, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Color.FromRgb(0x29, 0x80, 0xB9)), Foreground = Brushes.White, BorderThickness = new Thickness(0),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "👁  Le lire avec la vision", FontSize = 13, FontWeight = FontWeights.SemiBold },
                        new TextBlock
                        {
                            Text = $"{modele}, page par page (8 pages au plus). Une lecture partielle est gardée, les passages " +
                                   "illisibles sont marqués. Compter une à deux minutes ; le texte lu sera signalé « à vérifier ».",
                            FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.9, Margin = new Thickness(0, 2, 0, 0)
                        }
                    }
                }
            };
            vision.Click += (_, _) => { Choix = DocumentService.ChoixIllisible.Vision; DialogResult = true; };
            pile.Children.Add(vision);

            // 2. Sans lecture
            var categories = new ComboBox { Width = 200, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            foreach (var c in DocumentCategories.All)
                categories.Items.Add(new ComboBoxItem { Content = DocumentCategories.GetDisplayName(c), Tag = c });
            categories.SelectedIndex = System.Array.IndexOf(DocumentCategories.All, DocumentCategories.Autres);

            var sansLecture = new Button
            {
                Content = "📁  Le ranger sans lecture dans :", Padding = new Thickness(12, 6, 12, 6),
                Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(0xAE, 0xB6, 0xBF))
            };
            sansLecture.Click += (_, _) =>
            {
                Choix = DocumentService.ChoixIllisible.SansLecture;
                Categorie = (categories.SelectedItem as ComboBoxItem)?.Tag as string ?? DocumentCategories.Autres;
                DialogResult = true;
            };
            var ligne = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            ligne.Children.Add(sansLecture);
            ligne.Children.Add(categories);
            pile.Children.Add(ligne);
            pile.Children.Add(new TextBlock
            {
                Text = "Le fichier est alors dans le dossier du patient, consultable, mais sans synthèse.",
                FontSize = 11, Foreground = Brushes.Gray, Margin = new Thickness(0, 4, 0, 0)
            });

            var annuler = new Button { Content = "Annuler", Padding = new Thickness(14, 4, 14, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), IsCancel = true };
            pile.Children.Add(annuler);

            Content = pile;
        }
    }
}
