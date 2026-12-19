using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MedCompanion.Models;
using MedCompanion.Services.Sam;

namespace MedCompanion.Dialogs
{
    /// <summary>
    /// Fenêtre de confirmation rapide (1 clic) lorsqu'une ordonnance imprimée depuis Doctolib
    /// est détectée et lue par Sam (Qwen 4 Vision).
    /// S'affiche au-dessus même de la fenêtre Doctolib embarquée (Win32 HWND) et garantit
    /// qu'aucune ordonnance n'est jamais classée dans un mauvais dossier patient.
    /// </summary>
    public sealed class SamOrdonnanceConfirmDialog : Window
    {
        private readonly ComboBox _patientCombo;
        private readonly CheckBox _securiseeCheck;
        private readonly CheckBox _creerNoteCheck;
        private readonly TextBox _traitementBox;

        public PatientIndexEntry? PatientSelectionne => _patientCombo.SelectedItem as PatientIndexEntry;
        public bool EstSecurisee => _securiseeCheck.IsChecked == true;
        public bool CreerNote => _creerNoteCheck.IsChecked == true;
        public string TexteTraitement => _traitementBox.Text.Trim();

        public SamOrdonnanceConfirmDialog(SamOrdonnanceAnalyse analyse, IReadOnlyList<PatientIndexEntry> tousPatients)
        {
            Title = analyse.EstSecurisee
                ? "Sam — Ordonnance sécurisée détectée"
                : "Sam — Ordonnance Doctolib détectée";
            Width = 820;
            Height = 520;
            MinWidth = 680;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ── En-tête ──
            var headerBg = analyse.EstSecurisee ? Color.FromRgb(0xF5, 0xF3, 0xFF) : Color.FromRgb(0xEC, 0xFD, 0xF5);
            var headerBd = analyse.EstSecurisee ? Color.FromRgb(0xC4, 0xB5, 0xFD) : Color.FromRgb(0x6E, 0xE7, 0xB7);
            var headerFg = analyse.EstSecurisee ? Color.FromRgb(0x5B, 0x21, 0xB6) : Color.FromRgb(0x06, 0x5F, 0x46);

            var header = new Border
            {
                Background = new SolidColorBrush(headerBg),
                BorderBrush = new SolidColorBrush(headerBd),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var headerStack = new StackPanel();
            headerStack.Children.Add(new TextBlock
            {
                Text = analyse.EstSecurisee
                    ? "🔐 Ordonnance sécurisée détectée par Sam (Qwen 4 Vision)"
                    : "📄 Ordonnance Doctolib détectée par Sam (Qwen 4 Vision)",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(headerFg)
            });
            headerStack.Children.Add(new TextBlock
            {
                Text = $"Imprimante : {analyse.ImprimanteNom} · Vérifiez le patient et le traitement puis cliquez sur « Classer ».",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)),
                Margin = new Thickness(0, 2, 0, 0)
            });
            header.Child = headerStack;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // ── Corps : Aperçu capture à gauche + Métadonnées à droite ──
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });

            // Colonne gauche : aperçu image
            var imgBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4)
            };
            var img = new Image { Stretch = Stretch.Uniform };
            try
            {
                using var ms = new MemoryStream(analyse.ImagePng);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                img.Source = bmp;
            }
            catch { }
            imgBorder.Child = img;
            Grid.SetColumn(imgBorder, 0);
            body.Children.Add(imgBorder);

            // Colonne droite : dossier patient + médicaments
            var right = new StackPanel();

            // Contrôle identité
            var matchBg = analyse.CorrespondanceCertaine ? Color.FromRgb(0xEC, 0xFD, 0xF5) : Color.FromRgb(0xFF, 0xFB, 0xEB);
            var matchBd = analyse.CorrespondanceCertaine ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0xF5, 0x9E, 0x0B);
            var matchFg = analyse.CorrespondanceCertaine ? Color.FromRgb(0x06, 0x5F, 0x46) : Color.FromRgb(0x92, 0x40, 0x0E);

            var matchBox = new Border
            {
                Background = new SolidColorBrush(matchBg),
                BorderBrush = new SolidColorBrush(matchBd),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 10)
            };
            matchBox.Child = new TextBlock
            {
                Text = (analyse.CorrespondanceCertaine ? "✅ " : "⚠️ ") + analyse.RaisonCorrespondance,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(matchFg),
                TextWrapping = TextWrapping.Wrap
            };
            right.Children.Add(matchBox);

            right.Children.Add(new TextBlock
            {
                Text = "Dossier patient cible :",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            var patientsTries = tousPatients.OrderBy(p => p.NomComplet, StringComparer.CurrentCultureIgnoreCase).ToList();
            _patientCombo = new ComboBox
            {
                ItemsSource = patientsTries,
                DisplayMemberPath = nameof(PatientIndexEntry.NomComplet),
                IsEditable = true,
                IsTextSearchEnabled = true,
                Padding = new Thickness(6, 4, 6, 4),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10)
            };
            if (analyse.PatientPropose != null)
            {
                var found = patientsTries.FirstOrDefault(p =>
                    string.Equals(p.DirectoryPath, analyse.PatientPropose.DirectoryPath, StringComparison.OrdinalIgnoreCase));
                _patientCombo.SelectedItem = found ?? analyse.PatientPropose;
            }
            right.Children.Add(_patientCombo);

            _securiseeCheck = new CheckBox
            {
                Content = "🔐 Ordonnance sécurisée (stupéfiants / 28 jours)",
                IsChecked = analyse.EstSecurisee,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x5B, 0x21, 0xB6)),
                Margin = new Thickness(0, 0, 0, 8)
            };
            right.Children.Add(_securiseeCheck);

            right.Children.Add(new TextBlock
            {
                Text = "Prescription lue par Sam (modifiable) :",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            _traitementBox = new TextBox
            {
                Text = ConstruireResumeMedicaments(analyse),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 135,
                FontSize = 12,
                Padding = new Thickness(8),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
                Margin = new Thickness(0, 0, 0, 8)
            };
            right.Children.Add(_traitementBox);

            _creerNoteCheck = new CheckBox
            {
                Content = "📝 Créer aussi une note horodatée de prescription dans le dossier",
                IsChecked = true,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55))
            };
            right.Children.Add(_creerNoteCheck);

            Grid.SetColumn(right, 2);
            body.Children.Add(right);

            Grid.SetRow(body, 1);
            root.Children.Add(body);

            // ── Pied de page ──
            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };

            var btnIgnorer = new Button
            {
                Content = "🗑️ Ignorer",
                Padding = new Thickness(14, 7, 14, 7),
                Margin = new Thickness(0, 0, 10, 0),
                FontSize = 12,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = Brushes.White,
                Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x1B, 0x1B)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5))
            };
            btnIgnorer.Click += (_, _) => { DialogResult = false; Close(); };

            var btnClasser = new Button
            {
                Content = "✅ Classer dans le dossier",
                Padding = new Thickness(18, 7, 18, 7),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0)
            };
            btnClasser.Click += (_, _) =>
            {
                if (PatientSelectionne == null)
                {
                    MessageBox.Show("Sélectionnez le dossier patient cible avant de classer l'ordonnance.",
                        "Patient requis", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                DialogResult = true;
                Close();
            };

            footer.Children.Add(btnIgnorer);
            footer.Children.Add(btnClasser);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;
        }

        private static string ConstruireResumeMedicaments(SamOrdonnanceAnalyse analyse)
        {
            if (analyse.Medicaments.Count == 0)
                return string.IsNullOrWhiteSpace(analyse.ResumeCourt)
                    ? "Ordonnance Doctolib (détail non extrait — à compléter si souhaité)."
                    : analyse.ResumeCourt;

            var sb = new StringBuilder();
            foreach (var m in analyse.Medicaments)
            {
                sb.Append($"• {m.Nom}");
                if (!string.IsNullOrWhiteSpace(m.Posologie)) sb.Append($" — {m.Posologie}");
                if (!string.IsNullOrWhiteSpace(m.Duree)) sb.Append($" ({m.Duree})");
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
    }
}
