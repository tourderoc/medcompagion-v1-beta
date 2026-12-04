using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MedCompanion.Services;
using MedCompanion.Services.Restitutions;

namespace MedCompanion.Views.Consultation
{
    public partial class ContextCompletionWindow : Window
    {
        public PatientContextDetails CompletedDetails { get; private set; }
        public bool IsSaved { get; private set; } = false;

        // Recherche partagée avec la question de rentrée (alias, socle local, repli réseau).
        private readonly EcoleRecherche _recherche = new();
        private EcoleLocaleService    _ecoleLocale => _recherche.Locale;
        private EcoleSurcoucheService _surcouche   => _recherche.Surcouche;
        private EcoleAnnuaireResult? _selectedEcole;

        /// <summary>
        /// Saisie du médecin au moment de la recherche, conservée pour pouvoir l'enregistrer comme
        /// nom d'usage si elle ne correspondait pas au nom officiel de l'établissement retenu.
        /// </summary>
        private string _saisieRecherche = "";

        public ContextCompletionWindow(PatientContextDetails prefilledDetails)
        {
            InitializeComponent();
            CompletedDetails = prefilledDetails ?? new PatientContextDetails();
            ConfigureSections();
            PopulateFields();
            SetupWatermarks();
            RafraichirEtatAnnuaire();
        }

        private void ConfigureSections()
        {
            var d = CompletedDetails;

            // Section âge : visible si DDN absente OU discordance
            bool showAge = d.NeedsDobEntry || d.HasAgeDiscrepancy;
            AgeSectionBorder.Visibility = showAge ? Visibility.Visible : Visibility.Collapsed;

            // Le contexte complet s'affiche désormais à TOUT ÂGE : le formulaire de complétion est
            // remis aux parents d'adolescents comme à ceux d'enfants, et il a besoin de l'école, des
            // parents et surtout de la situation parentale — qui commande le nombre d'adresses.
            // Auparavant réservé aux 3-11 ans, ce qui laissait le formulaire d'un ado sans aucun
            // pré-remplissage.
            FullContextPanel.Visibility = Visibility.Visible;

            // Seules les acquisitions développementales restent bornées : marche, langage et
            // propreté n'ont pas de sens passé l'enfance.
            DeveloppementBorder.Visibility = d.ShowFullContext ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PopulateFields()
        {
            var d = CompletedDetails;

            // Section âge
            if (d.AgeCalcule.HasValue)
                TxtAgeCalculeDisplay.Text = $"{d.AgeCalcule} ans";
            else
                TxtAgeCalculeDisplay.Text = "Non calculé (DDN absente)";

            if (d.AgeInterrogatoire.HasValue)
                TxtAgeInterrDisplay.Text = $"{d.AgeInterrogatoire} ans";
            else
                TxtAgeInterrDisplay.Text = "—";

            if (!string.IsNullOrEmpty(d.DateNaissanceActuelle))
            {
                // Afficher en dd/MM/yyyy
                if (DateTime.TryParse(d.DateNaissanceActuelle, out var dob))
                    TxtDobActuelleInfo.Text = $"DDN actuellement enregistrée : {dob:dd/MM/yyyy}";
                else
                    TxtDobActuelleInfo.Text = $"DDN actuellement enregistrée : {d.DateNaissanceActuelle}";
                // Pré-remplir le champ de correction avec la valeur actuelle
                TxtDobCorrigee.Text = TxtDobActuelleInfo.Text.Replace("DDN actuellement enregistrée : ", "");
            }
            else
            {
                TxtDobActuelleInfo.Text = "Aucune date de naissance dans le dossier.";
                TxtDobCorrigee.Text = "";
            }

            // Contexte : rempli à tout âge, comme le panneau qui l'affiche (voir ConfigureSections).
            {
                AppliquerSituationParentale(d.SituationParentale);

                TxtEcole.Text = d.Ecole ?? "";
                TxtEcoleLieu.Text = d.EcoleLieu ?? "";
                TxtClasse.Text = d.Classe ?? "";

                // Coordonnées école déjà connues → préremplir et afficher le bloc
                TxtEcoleAdresse.Text = d.EcoleAdresse ?? "";
                TxtEcoleTel.Text     = d.EcoleTelephone ?? "";
                TxtEcoleEmail.Text   = d.EcoleEmail ?? "";
                if (!string.IsNullOrWhiteSpace(d.EcoleAdresse) ||
                    !string.IsNullOrWhiteSpace(d.EcoleTelephone) ||
                    !string.IsNullOrWhiteSpace(d.EcoleEmail))
                {
                    PanelCoordonnees.Visibility = Visibility.Visible;
                }
                TxtMereNom.Text = d.MereNom ?? "";
                TxtMereAge.Text = d.MereAge ?? "";
                TxtMereJob.Text = d.MereJob ?? "";
                TxtPereNom.Text = d.PereNom ?? "";
                TxtPereAge.Text = d.PereAge ?? "";
                TxtPereJob.Text = d.PereJob ?? "";
                TxtFratrie.Text = d.Fratrie ?? "";
                TxtMarche.Text = d.MarcheAge ?? "";
                TxtLangage.Text = d.LangageAcq ?? "";
                TxtProprete.Text = d.PropreteAcq ?? "";
            }
        }

        private void SetupWatermarks()
        {
            // Plus de garde sur ShowFullContext : les champs concernés (parents, école) sont
            // désormais affichés à tout âge, ils doivent donc porter leur libellé indicatif.

            AddWatermark(TxtMereNom, "Prénom");
            AddWatermark(TxtMereAge, "Âge");
            AddWatermark(TxtMereJob, "Profession");
            AddWatermark(TxtPereNom, "Prénom");
            AddWatermark(TxtPereAge, "Âge");
            AddWatermark(TxtPereJob, "Profession");
        }

        private void AddWatermark(TextBox textBox, string watermarkText)
        {
            if (string.IsNullOrWhiteSpace(textBox.Text))
            {
                textBox.Text = watermarkText;
                textBox.Foreground = Brushes.LightGray;
            }

            textBox.GotFocus += (s, e) =>
            {
                if (textBox.Text == watermarkText && textBox.Foreground == Brushes.LightGray)
                {
                    textBox.Text = "";
                    textBox.Foreground = Brushes.Black;
                }
            };

            textBox.LostFocus += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(textBox.Text))
                {
                    textBox.Text = watermarkText;
                    textBox.Foreground = Brushes.LightGray;
                }
            };
        }

        private string GetCleanText(TextBox textBox, string watermark)
        {
            var text = textBox.Text.Trim();
            if (text == watermark && textBox.Foreground == Brushes.LightGray)
                return "";
            return text;
        }

        // ── Recherche de l'école dans l'Annuaire Éducation Nationale ─────────────

        private async void BtnRechercheEcole_Click(object sender, RoutedEventArgs e)
        {
            var nom    = TxtEcole.Text.Trim();
            var commune = TxtEcoleLieu.Text.Trim();

            if (string.IsNullOrWhiteSpace(nom))
            {
                ShowRechercheStatut("Renseignez d'abord le nom de l'école.", isError: true);
                return;
            }

            BtnRechercheEcole.IsEnabled = false;
            PanelResultats.Visibility = Visibility.Collapsed;
            _saisieRecherche = nom;

            try
            {
                var (resultats, statut, erreur) = await _recherche.RechercherAsync(
                    nom, commune, enCours => ShowRechercheStatut(enCours, isError: false));

                if (resultats.Count > 0) AfficherResultats(resultats);
                ShowRechercheStatut(statut, erreur);
            }
            catch (Exception ex)
            {
                ShowRechercheStatut($"Erreur : {ex.Message}", isError: true);
            }
            finally
            {
                BtnRechercheEcole.IsEnabled = true;
            }
        }

        /// <summary>
        /// Présente les résultats. Même avec un seul, la liste reste visible : la recherche étant
        /// désormais approximative, un résultat unique n'est plus une certitude — le médecin doit
        /// pouvoir voir sur quoi il est tombé avant de valider les coordonnées.
        /// </summary>
        private void AfficherResultats(System.Collections.Generic.List<EcoleAnnuaireResult> resultats)
        {
            // La liste reste en fiches OFFICIELLES ; les corrections ne sont appliquées qu'à
            // l'affichage des coordonnées (FillCoordonnees), pour garder de quoi comparer au moment
            // d'enregistrer ce que le médecin a réellement changé.
            FillCoordonnees(resultats[0]);

            if (resultats.Count > 1)
            {
                CmbEcoleResultats.ItemsSource   = resultats;
                CmbEcoleResultats.SelectedIndex = 0;
                PanelResultats.Visibility       = Visibility.Visible;
            }
        }

        // ── Annuaire local : état et actualisation ──────────────────────────────

        /// <summary>
        /// Affiche l'état de la copie locale. Appelé à l'ouverture et après chaque téléchargement.
        /// </summary>
        private void RafraichirEtatAnnuaire()
        {
            var date = _ecoleLocale.DateTelechargement;

            if (date == null)
            {
                TxtAnnuaireEtat.Text = "Annuaire local absent — les recherches passent par internet.";
                return;
            }

            var jours = (int)(DateTime.Now - date.Value).TotalDays;
            var perso = _surcouche.NombreAlias + _surcouche.NombreCorrections;
            var suffixePerso = perso > 0 ? $" · {perso} entrée(s) personnelle(s)" : "";

            TxtAnnuaireEtat.Text = jours > 180
                ? $"Annuaire local du {date:dd/MM/yyyy} — {jours} jours, une actualisation serait utile{suffixePerso}"
                : $"Annuaire local du {date:dd/MM/yyyy}{suffixePerso}";
        }

        private async void BtnTelechargerAnnuaire_Click(object sender, RoutedEventArgs e)
        {
            BtnTelechargerAnnuaire.IsEnabled = false;
            BtnRechercheEcole.IsEnabled = false;

            try
            {
                TxtAnnuaireEtat.Text = "Téléchargement de l'annuaire (~25 Mo)...";

                var (ok, nombre, erreur) = await _ecoleLocale.TelechargerAsync(octets =>
                {
                    // Le téléchargement se fait hors du thread UI : repasser par le Dispatcher.
                    Dispatcher.InvokeAsync(() =>
                        TxtAnnuaireEtat.Text = $"Téléchargement... {octets / 1024 / 1024} Mo");
                });

                if (!ok)
                {
                    TxtAnnuaireEtat.Text = erreur ?? "Téléchargement impossible.";
                    return;
                }

                // Les alias et corrections vivent dans un fichier distinct : remplacer l'annuaire
                // ne les touche pas, ils se réappliquent sur les fiches fraîches.
                RafraichirEtatAnnuaire();
                ShowRechercheStatut($"✓ Annuaire local à jour — {nombre:N0} établissements, recherche hors ligne.", isError: false);
            }
            catch (Exception ex)
            {
                TxtAnnuaireEtat.Text = $"Échec : {ex.Message}";
            }
            finally
            {
                BtnTelechargerAnnuaire.IsEnabled = true;
                BtnRechercheEcole.IsEnabled = true;
            }
        }

        private void CmbEcoleResultats_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbEcoleResultats.SelectedItem is EcoleAnnuaireResult result)
                FillCoordonnees(result);
        }

        private void FillCoordonnees(EcoleAnnuaireResult r)
        {
            // On retient la fiche OFFICIELLE : c'est elle qui sert de référence pour distinguer,
            // à l'enregistrement, ce que le médecin a corrigé de ce qui venait de l'annuaire.
            _selectedEcole = r;

            // ... mais on affiche la version corrigée, s'il a déjà rectifié cet établissement.
            var affiche = _surcouche.Appliquer(r);

            // Aligner nom/commune sur les valeurs officielles
            if (!string.IsNullOrWhiteSpace(affiche.Nom))     TxtEcole.Text     = affiche.Nom;
            if (!string.IsNullOrWhiteSpace(affiche.Commune)) TxtEcoleLieu.Text = affiche.Commune;

            TxtEcoleAdresse.Text = affiche.Adresse;
            TxtEcoleTel.Text     = affiche.Telephone;
            TxtEcoleEmail.Text   = affiche.Email;
            PanelCoordonnees.Visibility = Visibility.Visible;
        }

        private void ShowRechercheStatut(string message, bool isError)
        {
            TxtRechercheStatut.Text = message;
            TxtRechercheStatut.Foreground = isError ? Brushes.IndianRed : new SolidColorBrush(Color.FromRgb(0x7F, 0x8C, 0x8D));
            TxtRechercheStatut.Visibility = Visibility.Visible;
        }

        // ── Situation parentale ─────────────────────────────────────────────────

        /// <summary>Valeurs persistées. Aucune n'est cochée par défaut : voir <see cref="AppliquerSituationParentale"/>.</summary>
        private const string SituEnsemble          = "ensemble";
        private const string SituSeparesPrincipale = "separes_garde_principale";
        private const string SituSeparesAlternee   = "separes_garde_alternee";

        /// <summary>
        /// Coche l'état proposé par l'extraction. Volontairement AUCUN état par défaut quand la note
        /// ne dit rien : pré-cocher « parents ensemble » imprimerait sur le formulaire une
        /// affirmation sur la famille que personne n'a validée, et que les parents découvriraient en
        /// salle d'attente. Non renseigné vaut mieux que faux.
        /// </summary>
        private void AppliquerSituationParentale(string? valeur)
        {
            RadSituEnsemble.IsChecked          = valeur == SituEnsemble;
            RadSituSeparesPrincipale.IsChecked = valeur == SituSeparesPrincipale;
            RadSituSeparesAlternee.IsChecked   = valeur == SituSeparesAlternee;
        }

        private string? LireSituationParentale()
        {
            if (RadSituEnsemble.IsChecked == true)          return SituEnsemble;
            if (RadSituSeparesPrincipale.IsChecked == true) return SituSeparesPrincipale;
            if (RadSituSeparesAlternee.IsChecked == true)   return SituSeparesAlternee;
            return null;
        }

        private void BtnIgnore_Click(object sender, RoutedEventArgs e)
        {
            IsSaved = false;
            DialogResult = false;
            Close();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var d = CompletedDetails;

            // DDN corrigée (toujours collectée si la section est visible)
            string? dobCorrigee = null;
            if (AgeSectionBorder.Visibility == Visibility.Visible)
                dobCorrigee = TxtDobCorrigee.Text.Trim();

            CompletedDetails = new PatientContextDetails
            {
                // Préserver les flags
                ShowFullContext    = d.ShowFullContext,
                AgeCalcule         = d.AgeCalcule,
                AgeInterrogatoire  = d.AgeInterrogatoire,
                DateNaissanceActuelle = d.DateNaissanceActuelle,
                HasAgeDiscrepancy  = d.HasAgeDiscrepancy,
                NeedsDobEntry      = d.NeedsDobEntry,

                // DDN corrigée par le médecin
                DateNaissanceCorrigee = string.IsNullOrWhiteSpace(dobCorrigee) ? null : dobCorrigee,

                // Contexte, collecté à TOUT ÂGE depuis que le panneau est toujours affiché.
                // Le conditionner à ShowFullContext jetterait maintenant en silence ce que le
                // médecin vient de saisir pour un adolescent.
                Ecole     = TxtEcole.Text.Trim(),
                EcoleLieu = TxtEcoleLieu.Text.Trim(),
                Classe    = TxtClasse.Text.Trim(),

                // Coordonnées école (annuaire EN ou saisie manuelle)
                EcoleAdresse    = TxtEcoleAdresse.Text.Trim(),
                EcoleTelephone  = TxtEcoleTel.Text.Trim(),
                EcoleEmail      = TxtEcoleEmail.Text.Trim(),
                EcoleCodePostal = _selectedEcole?.CodePostal ?? "",
                EcoleUai        = _selectedEcole?.Uai ?? "",
                MereNom  = GetCleanText(TxtMereNom, "Prénom"),
                MereAge  = GetCleanText(TxtMereAge, "Âge"),
                MereJob  = GetCleanText(TxtMereJob, "Profession"),
                PereNom  = GetCleanText(TxtPereNom, "Prénom"),
                PereAge  = GetCleanText(TxtPereAge, "Âge"),
                PereJob  = GetCleanText(TxtPereJob, "Profession"),
                Fratrie  = TxtFratrie.Text.Trim(),

                SituationParentale = LireSituationParentale(),

                // Acquisitions développementales : le bloc reste masqué hors 3-11 ans, donc ses
                // champs y sont vides — inutile de les enregistrer.
                MarcheAge  = d.ShowFullContext ? TxtMarche.Text.Trim() : null,
                LangageAcq = d.ShowFullContext ? TxtLangage.Text.Trim() : null,
                PropreteAcq = d.ShowFullContext ? TxtProprete.Text.Trim() : null,
            };

            ApprendreDeLaSaisie();

            IsSaved = true;
            DialogResult = true;
            Close();
        }

        /// <summary>
        /// Retient ce que cette consultation vient d'apprendre sur l'école — la seule source
        /// possible pour ces deux informations, absentes de l'annuaire officiel :
        ///  • la façon dont le médecin nomme l'établissement, quand elle diffère du nom officiel ;
        ///  • les coordonnées qu'il a rectifiées à la main.
        /// Silencieux : rien à valider, l'apprentissage se fait en enregistrant la consultation.
        /// </summary>
        private void ApprendreDeLaSaisie()
            => _recherche.Apprendre(_saisieRecherche, _selectedEcole,
                                    TxtEcoleEmail.Text.Trim(), TxtEcoleTel.Text.Trim(), TxtEcoleAdresse.Text.Trim());
    }
}
