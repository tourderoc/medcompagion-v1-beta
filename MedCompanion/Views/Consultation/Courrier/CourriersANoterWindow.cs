using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using MedCompanion.Services.Courriers;
using MedCompanion.ViewModels;

namespace MedCompanion.Views.Consultation.Courrier
{
    /// <summary>
    /// Les courriers personnalisés des 7 derniers jours qui attendent une note, tous patients
    /// confondus (PLAN_COURRIERS_CONSULTATION.md, étape 4). C'est la liste qu'Élise ouvrira au
    /// récapitulatif du soir ; en attendant, le compteur de la carte Courriers y mène.
    /// </summary>
    public class CourriersANoterWindow : Window
    {
        public CourriersANoterWindow(IReadOnlyList<CourrierCartouche> cartouches, Action<CourrierDossierItem> ouvrirPdf)
        {
            Title = "Courriers à noter";
            Width = 760;
            Height = 620;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA));

            var pile = new StackPanel { Margin = new Thickness(18) };
            pile.Children.Add(new TextBlock
            {
                Text = cartouches.Count == 0
                    ? "Aucun courrier à noter. Merci !"
                    : $"Une note de 1 à 5 étoiles apprend à Med comment vous voulez vos courriers. Facultatif. " +
                      $"Med ne le demande plus pour un destinataire quand {ApprentissageCourriers.QuotaParDestinataire} de ses courriers sont notés.",
                FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x5D, 0x6D, 0x7E)),
                Margin = new Thickness(0, 0, 0, 12)
            });

            foreach (var c in cartouches)
                pile.Children.Add(Ligne(c, ouvrirPdf));

            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = pile };
        }

        private static UIElement Ligne(CourrierCartouche c, Action<CourrierDossierItem> ouvrirPdf)
        {
            var bord = new Border
            {
                Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0xE2, 0xEC)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var grille = new Grid();
            grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grille.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var texte = new StackPanel();
            var titre = new TextBlock
            {
                Text = $"{c.DateTexte} — {c.Type}", FontWeight = FontWeights.SemiBold, FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x11, 0x78, 0x64)), Cursor = Cursors.Hand,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = "Ouvrir le PDF"
            };
            titre.MouseLeftButtonUp += (_, _) => ouvrirPdf(c.Item);
            texte.Children.Add(titre);
            texte.Children.Add(new TextBlock { Text = c.Destinataire, FontSize = 11, Foreground = Brushes.Gray });

            // Commentaire à 1-2 étoiles
            var commentaire = new TextBox { FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(4, 2, 4, 2) };
            commentaire.SetBinding(TextBox.TextProperty, new Binding(nameof(NotationEtoiles.Commentaire))
                { Source = c.Notation, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            var blocCommentaire = new StackPanel();
            blocCommentaire.Children.Add(new TextBlock { Text = "Qu'est-ce qui n'allait pas ?", FontSize = 11, Foreground = Brushes.SaddleBrown, Margin = new Thickness(0, 4, 0, 0) });
            blocCommentaire.Children.Add(commentaire);
            blocCommentaire.SetBinding(VisibilityProperty, new Binding(nameof(NotationEtoiles.DemandeCommentaire))
                { Source = c.Notation, Converter = new BooleanToVisibilityConverter() });
            texte.Children.Add(blocCommentaire);
            grille.Children.Add(texte);

            var etoiles = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            void Dessiner()
            {
                etoiles.Children.Clear();
                foreach (var e in c.Notation.Etoiles)
                {
                    var b = new TextBlock
                    {
                        Text = e.Pleine ? "★" : "☆", FontSize = 22, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 2, 0),
                        Foreground = e.Pleine ? new SolidColorBrush(Color.FromRgb(0xF1, 0xC4, 0x0F)) : Brushes.Silver,
                        ToolTip = $"{e.Numero} sur 5"
                    };
                    var n = e.Numero;
                    b.MouseLeftButtonUp += (_, _) => c.Notation.Noter(n);
                    etoiles.Children.Add(b);
                }
            }
            Dessiner();
            c.Notation.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NotationEtoiles.Etoiles)) Dessiner(); };
            Grid.SetColumn(etoiles, 1);
            grille.Children.Add(etoiles);

            bord.Child = grille;
            return bord;
        }
    }
}
