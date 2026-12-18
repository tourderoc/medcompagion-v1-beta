using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MedCompanion.Services.Sam;

namespace MedCompanion.Dialogs
{
    /// <summary>
    /// Fenêtre de relecture et validation d'un brouillon de consultation préparé par Sam.
    /// Le médecin peut ajuster le texte avant de le valider (crée la vraie note datée du jour
    /// de la séance et supprime le brouillon) ou le supprimer sans trace.
    /// </summary>
    public sealed class SamBrouillonDialog : Window
    {
        public enum Resultat { Annule, Valide, Supprime }

        public Resultat Choix { get; private set; } = Resultat.Annule;
        public string TexteFinal => _editeur.Text;

        private readonly TextBox _editeur;

        public SamBrouillonDialog(SamBrouillon brouillon)
        {
            Title = $"🩺 Proposition de Sam — {brouillon.PatientNom}";
            Width = 760;
            Height = 620;
            MinWidth = 560;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA));

            var grid = new Grid { Margin = new Thickness(18) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // En-tête
            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xE8, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xB4, 0xFE)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var headerStack = new StackPanel();
            headerStack.Children.Add(new TextBlock
            {
                Text = $"🩺 Brouillon de Sam — {brouillon.LibelleDate} (non validé)",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x58, 0x1C, 0x87))
            });
            var meta = $"Micro : {(string.IsNullOrWhiteSpace(brouillon.MicroUtilise) ? "?" : brouillon.MicroUtilise)}  ·  " +
                       $"{brouillon.NbMots} mots entendus ({brouillon.DureeParoleSecondes} s de parole)  ·  " +
                       $"niveau moyen {brouillon.NiveauMoyenDb:0.0} dBFS";
            headerStack.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x21, 0xA8)),
                Margin = new Thickness(0, 4, 0, 0)
            });
            headerStack.Children.Add(new TextBlock
            {
                Text = "Relisez ou ajustez librement ci-dessous : « Valider » créera la vraie note datée de cette consultation et supprimera ce brouillon.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
            header.Child = headerStack;
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            // Éditeur
            _editeur = new TextBox
            {
                Text = brouillon.ResumeStructure ?? "",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                Padding = new Thickness(12),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
                BorderThickness = new Thickness(1)
            };
            Grid.SetRow(_editeur, 1);
            grid.Children.Add(_editeur);

            // Boutons
            var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };

            var btnSupprimer = CreerBouton("🗑️ Supprimer ce brouillon", Color.FromRgb(0xDC, 0x26, 0x26), Brushes.White);
            btnSupprimer.Click += (_, _) =>
            {
                var rep = MessageBox.Show("Supprimer définitivement ce brouillon de Sam ?", "Confirmer",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (rep == MessageBoxResult.Yes)
                {
                    Choix = Resultat.Supprime;
                    DialogResult = true;
                    Close();
                }
            };
            DockPanel.SetDock(btnSupprimer, Dock.Left);
            footer.Children.Add(btnSupprimer);

            var droite = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnPlusTard = CreerBouton("Plus tard", Color.FromRgb(0x64, 0x74, 0x8B), Brushes.White);
            btnPlusTard.Margin = new Thickness(0, 0, 10, 0);
            btnPlusTard.Click += (_, _) => { Choix = Resultat.Annule; DialogResult = false; Close(); };

            var btnValider = CreerBouton("✅ Valider et enregistrer dans le dossier", Color.FromRgb(0x16, 0xA3, 0x4A), Brushes.White);
            btnValider.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(_editeur.Text))
                {
                    MessageBox.Show("Le texte est vide.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                Choix = Resultat.Valide;
                DialogResult = true;
                Close();
            };

            droite.Children.Add(btnPlusTard);
            droite.Children.Add(btnValider);
            footer.Children.Add(droite);

            Grid.SetRow(footer, 2);
            grid.Children.Add(footer);

            Content = grid;
        }

        private static Button CreerBouton(string texte, Color fond, Brush fg) => new()
        {
            Content = texte,
            Background = new SolidColorBrush(fond),
            Foreground = fg,
            Padding = new Thickness(14, 8, 14, 8),
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand
        };
    }
}
