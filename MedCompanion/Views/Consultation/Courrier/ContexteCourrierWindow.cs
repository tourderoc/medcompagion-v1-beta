using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MedCompanion.Services.Courriers;

namespace MedCompanion.Views.Consultation.Courrier
{
    /// <summary>
    /// Ce que Med lira pour un courrier personnalisé : les sources, puis le texte assemblé, tel
    /// quel. Sert au médecin à juger si c'est suffisant et sans âge ni classe périmés
    /// (PLAN_COURRIERS_CONSULTATION.md, étape 2).
    /// </summary>
    public class ContexteCourrierWindow : Window
    {
        public ContexteCourrierWindow(string patient, ContexteCourrier contexte)
        {
            Title = $"Ce que Med lira — {patient}";
            Width = 900;
            Height = 760;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA));

            var haut = new StackPanel { Margin = new Thickness(18, 14, 18, 8) };
            haut.Children.Add(new TextBlock
            {
                Text = contexte.AvecDossierV2
                    ? "Dossier de restitution complet : sa version condensée, puis ce qui est venu après."
                    : "Pas de dossier de restitution complet : carte, 1ère consultation, synthèse, projet, bilans, dernières notes.",
                FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x61, 0x8D)),
                TextWrapping = TextWrapping.Wrap
            });
            foreach (var s in contexte.Sources)
                haut.Children.Add(new TextBlock { Text = "• " + s.Libelle, FontSize = 12, Margin = new Thickness(8, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            foreach (var a in contexte.Avertissements)
                haut.Children.Add(new TextBlock
                {
                    Text = "⚠ " + a, FontSize = 12, Margin = new Thickness(8, 3, 0, 0), TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xA0, 0x40, 0x00))
                });
            haut.Children.Add(new TextBlock
            {
                Text = $"{contexte.Texte.Length:N0} caractères. Les faits d'identité (âge, classe, école) ne viennent pas d'ici : ils sont lus dans la fiche au moment du courrier.",
                FontSize = 11, FontStyle = FontStyles.Italic, Foreground = Brushes.Gray, Margin = new Thickness(0, 8, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });

            var texte = new TextBox
            {
                Text = contexte.Texte.Length > 0 ? contexte.Texte : "(rien)",
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Calibri"), FontSize = 13, Padding = new Thickness(10),
                Margin = new Thickness(18, 0, 18, 18), BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0xE2, 0xEC))
            };

            var racine = new DockPanel();
            DockPanel.SetDock(haut, Dock.Top);
            racine.Children.Add(haut);
            racine.Children.Add(texte);
            Content = racine;
        }
    }
}
