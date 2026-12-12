using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MedCompanion.Services.LLM;
using MedCompanion.Services.Systeme;

namespace MedCompanion.Views.Pilotage
{
    /// <summary>
    /// Une ligne par serveur llama.cpp (PLAN_MED_DEUX_SERVEURS.md, étape 5) : carte, port, modèle
    /// chargé, état, température et mémoire de la carte, avec un redémarrage et un arrêt propres à
    /// chaque serveur. En mode un seul serveur, une seule ligne.
    /// Les lignes sont construites une fois et seulement mises à jour : reconstruites toutes les
    /// 3 s, elles perdraient un clic tombé entre deux rafraîchissements.
    /// </summary>
    public partial class LlamaServerControl
    {
        private sealed class LigneServeur
        {
            public required LlamaCppServeur Serveur { get; init; }
            public required System.Windows.Shapes.Ellipse Point { get; init; }
            public required TextBlock Titre { get; init; }
            public required TextBlock Detail { get; init; }
            public required TextBlock Materiel { get; init; }
            public required Button Redemarrer { get; init; }
            public required Button Arreter { get; init; }
        }

        private readonly List<LigneServeur> _lignesServeurs = new();

        private void RemplirServeurs()
        {
            if (_lignesServeurs.Count == 0)
            {
                ConstruireLigne(LlamaCppServerManager.Principal);
                if (LlamaCppServerManager.V100 is { } v100) ConstruireLigne(v100);
            }

            ModeServeursText.Text = LlamaCppServerManager.ModeBasalt
                ? "Mode Basalt (Option B1) : Qwen4-35B et vision sur la 5060 Ti, Gemma 4 et voix d'Élise sur la V100 (réglage BasaltActif)."
                : LlamaCppServerManager.DeuxServeurs
                    ? "Deux serveurs : Gemma et la vision sur la 5060 Ti, Qwen sur la V100 (réglage LlamaCppDeuxServeurs)."
                    : "Un seul serveur : tous les modèles sur la carte principale, un à la fois (réglage LlamaCppDeuxServeurs).";

            foreach (var l in _lignesServeurs) MettreAJour(l);
        }

        private void ConstruireLigne(LlamaCppServeur serveur)
        {
            var point = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 4, 9, 0), VerticalAlignment = VerticalAlignment.Top };
            var titre = new TextBlock { Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold };
            var detail = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)), FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
            var materiel = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };

            var redemarrer = new Button { Style = (Style)FindResource("Btn"), Content = "⟳", ToolTip = $"Redémarrer le serveur de la {serveur.Nom}", Padding = new Thickness(10, 4, 10, 4) };
            var arreter    = new Button { Style = (Style)FindResource("Btn"), Content = "⏻", ToolTip = $"Arrêter le serveur de la {serveur.Nom} (il se relancera à la prochaine demande)", Background = new SolidColorBrush(Color.FromRgb(0xA9, 0x32, 0x26)), Padding = new Thickness(10, 4, 10, 4) };
            redemarrer.Click += async (_, _) => await RedemarrerServeurAsync(serveur, redemarrer);
            arreter.Click    += (_, _) => { serveur.Stop(); RefreshState(); };

            var textes = new StackPanel();
            textes.Children.Add(titre);
            textes.Children.Add(detail);
            textes.Children.Add(materiel);

            var boutons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            boutons.Children.Add(redemarrer);
            boutons.Children.Add(arreter);

            var grille = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grille.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grille.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grille.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(point, 0); Grid.SetColumn(textes, 1); Grid.SetColumn(boutons, 2);
            grille.Children.Add(point); grille.Children.Add(textes); grille.Children.Add(boutons);

            ServeursPanel.Children.Add(grille);
            _lignesServeurs.Add(new LigneServeur
            {
                Serveur = serveur, Point = point, Titre = titre, Detail = detail, Materiel = materiel,
                Redemarrer = redemarrer, Arreter = arreter
            });
        }

        private static void MettreAJour(LigneServeur l)
        {
            var s      = l.Serveur;
            var profil = s.RunningProfile;

            var (couleur, etat) = s.Etat switch
            {
                EtatMoteurLlm.Chargement => (Color.FromRgb(0xF1, 0xC4, 0x0F), "chargement"),
                EtatMoteurLlm.Pret       => (Color.FromRgb(0x2E, 0xCC, 0x71), "prêt"),
                EtatMoteurLlm.Genere     => (Color.FromRgb(0x2E, 0xCC, 0x71), "génère"),
                EtatMoteurLlm.Erreur     => (Color.FromRgb(0xE7, 0x4C, 0x3C), "erreur"),
                _                        => (Color.FromRgb(0x88, 0x88, 0x88), "arrêté")
            };
            l.Point.Fill = new SolidColorBrush(couleur);

            l.Titre.Text = $"{s.Nom}  ·  port {s.NumeroPort}  ·  {etat}";

            l.Detail.Text = profil != null
                ? $"{profil.ShortName}{(s.ModeVisionEnCours ? " (lecture d'image)" : "")}"
                : s.Etat is EtatMoteurLlm.Chargement or EtatMoteurLlm.Erreur
                    ? s.EtatMessage
                    : $"Aucun modèle — {LlamaCppServerManager.ProfilTexteDe(s).ShortName} au prochain appel";
            if (s.ContexteMax < int.MaxValue)
                l.Detail.Text += $"  ·  contexte plafonné à {s.ContexteMax:N0} sur cette carte";

            var r = SurveillanceGpu.Relever(s.Uuid);
            l.Materiel.Text = r == null
                ? "Carte non vue par le pilote NVIDIA."
                : $"{(r.TemperatureGpu is int t ? $"{t} °C" : "—")}" +
                  $"{(r.TemperatureMemoire is int tm ? $" (mémoire {tm} °C)" : "")}" +
                  $"  ·  {(r.VramUtiliseeMo is long u && r.VramTotaleMo is long tot ? $"{u / 1024.0:0.0} / {tot / 1024.0:0.0} Go" : "—")}" +
                  $"{(r.Watts is double w ? $"  ·  {w:0} W" : "")}";

            l.Arreter.IsEnabled    = s.IsRunning;
            l.Redemarrer.Content   = s.IsRunning ? "⟳" : "▶";
            l.Redemarrer.IsEnabled = LlamaCppProfiles.Enabled && s.Etat != EtatMoteurLlm.Chargement;
        }

        /// <summary>Redémarre UN serveur sur son modèle habituel (celui qu'il porte, ou à défaut celui
        /// de sa carte) — sans toucher à l'autre carte.</summary>
        private async Task RedemarrerServeurAsync(LlamaCppServeur serveur, Button bouton)
        {
            bouton.IsEnabled = false;
            try
            {
                var profil = serveur.RunningProfile is { } p && !serveur.ModeVisionEnCours
                    ? p
                    : LlamaCppServerManager.ProfilTexteDe(serveur);
                if (serveur.IsRunning) serveur.Stop();
                var (ok, msg) = await serveur.EnsureRunningAsync(profil, false, LlamaCppServerManager.ReasoningEnabled);
                if (!ok) ShowNotice($"{serveur.Nom} : {msg}");
            }
            finally
            {
                RefreshState();
            }
        }
    }
}
