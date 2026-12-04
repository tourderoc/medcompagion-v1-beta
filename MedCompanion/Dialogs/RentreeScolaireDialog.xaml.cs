using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MedCompanion.Models;
using MedCompanion.Services;

namespace MedCompanion.Dialogs
{
    /// <summary>
    /// Demande de confirmation de la scolarité après une rentrée.
    ///
    /// Elle s'ouvre au DÉBUT D'UNE SÉANCE, jamais à la simple ouverture d'un dossier : la réponse
    /// suppose un parent en face. Une boîte sans interlocuteur est une boîte qu'on ferme, et une
    /// boîte qu'on ferme par habitude cesse d'être lue.
    ///
    /// TROIS RÉPONSES, DEUX COMPORTEMENTS :
    ///  • Mettre à jour   → écrit école/classe (et les coordonnées), pose la date de confirmation
    ///  • Rien n'a changé → pose la date seule. Indispensable : un enfant qui redouble garde sa
    ///                      classe, et sans cette réponse la question reviendrait toute l'année.
    ///  • Plus tard       → n'écrit rien, redemandera à la prochaine séance
    ///
    /// L'école se vérifie dans l'annuaire comme au 1er entretien (<see cref="EcoleRecherche"/>) :
    /// sans cela, un changement d'établissement garderait l'adresse et le mail de l'ancienne école,
    /// et les courriers partiraient au mauvais endroit.
    /// </summary>
    public partial class RentreeScolaireDialog : Window
    {
        /// <summary>Ce que le médecin a répondu.</summary>
        public enum Reponse { PlusTard, Inchange, MiseAJour }

        public Reponse Choix  { get; private set; } = Reponse.PlusTard;

        private readonly PatientMetadata _meta;
        private readonly EcoleRecherche _recherche = new();

        /// <summary>Fiche OFFICIELLE retenue dans l'annuaire pendant cette fenêtre, s'il y en a une.</summary>
        private EcoleAnnuaireResult? _selection;
        private string _saisieRecherche = "";

        public RentreeScolaireDialog(PatientMetadata meta, DateTime aujourdhui)
        {
            InitializeComponent();
            _meta = meta;

            var age = string.IsNullOrWhiteSpace(meta.Dob) ? "" : $", {AgeDe(meta.Dob!)} ans";
            var derniere = meta.DateConfirmationScolarite.HasValue
                ? $"Dernière confirmation : {meta.DateConfirmationScolarite.Value:dd/MM/yyyy}"
                : "Scolarité jamais confirmée dans ce dossier";

            SousTitreTb.Text = $"{meta.NomComplet}{age} — année {Scolarite.AnneeScolaireDe(aujourdhui)}\n{derniere}";

            EcoleTb.Text   = meta.Ecole  ?? "";
            ClasseTb.Text  = meta.Classe ?? "";
            VilleTb.Text   = meta.EcoleCommune ?? "";
            AdresseTb.Text   = meta.EcoleAdresse   ?? "";
            TelephoneTb.Text = meta.EcoleTelephone ?? "";
            EmailTb.Text     = meta.EcoleEmail     ?? "";

            var dejaConnues = !string.IsNullOrWhiteSpace(meta.EcoleAdresse)
                           || !string.IsNullOrWhiteSpace(meta.EcoleTelephone)
                           || !string.IsNullOrWhiteSpace(meta.EcoleEmail);
            if (dejaConnues) CoordonneesPanel.Visibility = Visibility.Visible;

            if (!string.IsNullOrWhiteSpace(meta.EcoleUai))
                Statut("Établissement vérifié dans l'annuaire. En cas de changement d'école, vérifiez la nouvelle.", false);
            else if (!string.IsNullOrWhiteSpace(meta.Ecole))
                Statut("École jamais vérifiée dans l'annuaire — « Vérifier l'école » retrouve ses coordonnées.", true);
        }

        // ── Vérification dans l'annuaire ────────────────────────────────────────

        private async void Rechercher_Click(object sender, RoutedEventArgs e)
        {
            var nom = EcoleTb.Text.Trim();
            RechercherBtn.IsEnabled = false;
            ResultatsPanel.Visibility = Visibility.Collapsed;
            _saisieRecherche = nom;

            try
            {
                var (resultats, statut, erreur) = await _recherche.RechercherAsync(
                    nom, VilleTb.Text.Trim(), enCours => Statut(enCours, false));

                if (resultats.Count > 0)
                {
                    Remplir(resultats[0]);
                    if (resultats.Count > 1)
                    {
                        ResultatsCmb.ItemsSource   = resultats;
                        ResultatsCmb.SelectedIndex = 0;
                        ResultatsPanel.Visibility  = Visibility.Visible;
                    }
                }
                Statut(statut, erreur);
            }
            catch (Exception ex)
            {
                Statut($"Erreur : {ex.Message}", true);
            }
            finally
            {
                RechercherBtn.IsEnabled = true;
            }
        }

        private void Resultats_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ResultatsCmb.SelectedItem is EcoleAnnuaireResult r) Remplir(r);
        }

        private void Remplir(EcoleAnnuaireResult officiel)
        {
            _selection = officiel;
            var affiche = _recherche.Surcouche.Appliquer(officiel);   // corrections déjà faites par le médecin

            if (!string.IsNullOrWhiteSpace(affiche.Nom))     EcoleTb.Text = affiche.Nom;
            if (!string.IsNullOrWhiteSpace(affiche.Commune)) VilleTb.Text = affiche.Commune;
            AdresseTb.Text   = affiche.Adresse;
            TelephoneTb.Text = affiche.Telephone;
            EmailTb.Text     = affiche.Email;
            CoordonneesPanel.Visibility = Visibility.Visible;
        }

        private void Statut(string message, bool alerte)
        {
            StatutTb.Text = message;
            StatutTb.Foreground = alerte ? Brushes.IndianRed : new SolidColorBrush(Color.FromRgb(0x7F, 0x8C, 0x8D));
        }

        // ── Enregistrement ──────────────────────────────────────────────────────

        /// <summary>
        /// Écrit la réponse dans la fiche. Appelé par le service seulement pour « Mettre à jour ».
        /// </summary>
        public void Appliquer(PatientMetadata meta)
        {
            var ancienneEcole = meta.Ecole;
            meta.Ecole  = Texte(EcoleTb);
            meta.Classe = Texte(ClasseTb);

            if (_selection != null)
            {
                // École retrouvée dans l'annuaire : toutes les coordonnées viennent d'elle (et des
                // rectifications éventuelles du médecin dans les champs).
                meta.EcoleCommune    = Texte(VilleTb);
                meta.EcoleAdresse    = Texte(AdresseTb);
                meta.EcoleCodePostal = string.IsNullOrWhiteSpace(_selection.CodePostal) ? null : _selection.CodePostal;
                meta.EcoleTelephone  = Texte(TelephoneTb);
                meta.EcoleEmail      = Texte(EmailTb);
                meta.EcoleUai        = string.IsNullOrWhiteSpace(_selection.Uai) ? null : _selection.Uai;

                _recherche.Apprendre(_saisieRecherche, _selection,
                                     EmailTb.Text.Trim(), TelephoneTb.Text.Trim(), AdresseTb.Text.Trim());
            }
            else if (!MemeEcole(ancienneEcole, meta.Ecole))
            {
                // Nouvelle école saisie sans vérification : les coordonnées de l'ANCIENNE ne
                // valent plus rien. Mieux vaut un vide qu'une adresse fausse sur un courrier.
                meta.EcoleCommune    = Texte(VilleTb);
                meta.EcoleAdresse    = Texte(AdresseTb);
                meta.EcoleTelephone  = Texte(TelephoneTb);
                meta.EcoleEmail      = Texte(EmailTb);
                meta.EcoleCodePostal = null;
                meta.EcoleUai        = null;
            }
            else
            {
                // Même école : seules les rectifications à la main sont reprises.
                meta.EcoleCommune   = Texte(VilleTb);
                meta.EcoleAdresse   = Texte(AdresseTb);
                meta.EcoleTelephone = Texte(TelephoneTb);
                meta.EcoleEmail     = Texte(EmailTb);
            }
        }

        private static string? Texte(TextBox tb) => string.IsNullOrWhiteSpace(tb.Text) ? null : tb.Text.Trim();

        private static bool MemeEcole(string? a, string? b)
            => EcoleLocaleService.Normaliser(a) == EcoleLocaleService.Normaliser(b);

        private static int AgeDe(string dob)
        {
            if (!DateTime.TryParse(dob, out var d)) return 0;
            var age = DateTime.Today.Year - d.Year;
            if (d.Date > DateTime.Today.AddYears(-age)) age--;
            return Math.Max(age, 0);
        }

        private void MettreAJour_Click(object sender, RoutedEventArgs e)
        {
            Choix = Reponse.MiseAJour;
            DialogResult = true;
            Close();
        }

        private void Inchange_Click(object sender, RoutedEventArgs e)
        {
            // Une école vérifiée dans l'annuaire pendant la fenêtre complète la fiche même si rien
            // n'a changé pour l'enfant : perdre ces coordonnées serait absurde.
            Choix = _selection != null || CoordonneesModifiees() ? Reponse.MiseAJour : Reponse.Inchange;
            DialogResult = true;
            Close();
        }

        private bool CoordonneesModifiees()
            => Texte(AdresseTb)   != Vide(_meta.EcoleAdresse)
            || Texte(TelephoneTb) != Vide(_meta.EcoleTelephone)
            || Texte(EmailTb)     != Vide(_meta.EcoleEmail);

        private static string? Vide(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private void PlusTard_Click(object sender, RoutedEventArgs e)
        {
            Choix = Reponse.PlusTard;
            DialogResult = false;
            Close();
        }
    }
}
