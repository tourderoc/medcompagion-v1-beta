using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MedCompanion.Services
{
    /// <summary>
    /// La vérification d'un établissement scolaire, partagée par les deux écrans qui saisissent
    /// l'école : la complétion du 1er entretien et la question de rentrée. Un seul chemin, pour
    /// qu'un changement d'école à la rentrée soit vérifié exactement comme au premier jour.
    ///
    /// Ordre de recherche :
    ///  1. nom d'usage déjà appris (surcouche) ;
    ///  2. annuaire local, tolérant aux fautes sur le nom et la ville ;
    ///  3. repli réseau sur l'annuaire officiel, relancé sans la ville si elle ne donne rien.
    /// </summary>
    public class EcoleRecherche
    {
        private readonly EcoleAnnuaireService _reseau = new();
        public EcoleLocaleService    Locale    { get; } = new();
        public EcoleSurcoucheService Surcouche { get; } = new();

        /// <summary>
        /// Les fiches renvoyées sont OFFICIELLES : l'appelant applique la surcouche à l'affichage
        /// (<see cref="EcoleSurcoucheService.Appliquer"/>), pour garder de quoi comparer au moment
        /// d'enregistrer ce que le médecin a réellement corrigé.
        /// </summary>
        public async Task<(List<EcoleAnnuaireResult> resultats, string statut, bool erreur)> RechercherAsync(
            string nom, string? commune, Action<string>? enCours = null)
        {
            if (string.IsNullOrWhiteSpace(nom))
                return (new(), "Renseignez d'abord le nom de l'école.", true);

            // 1. Nom d'usage déjà appris — court-circuite tout le reste.
            var uaiConnu = Surcouche.ResoudreAlias(nom);
            if (uaiConnu != null)
            {
                var connue = Locale.TrouverParUai(uaiConnu);
                if (connue != null)
                    return (new() { connue }, "✓ École reconnue (nom d'usage enregistré).", false);
            }

            // 2. Socle local.
            if (Locale.AssurerCharge())
            {
                var locaux = Locale.Rechercher(nom, commune);
                if (locaux.Count > 0)
                    return (locaux, Message(locaux.Count, SuffixeFraicheur()), false);
            }

            // 3. Repli réseau : annuaire jamais téléchargé, ou établissement absent du socle
            //    (annuaire local vieilli, école récente).
            enCours?.Invoke(Locale.EstDisponible
                ? "Rien en local — recherche en ligne..."
                : "Annuaire local absent — recherche en ligne...");

            var (ok, results, error) = await _reseau.SearchAsync(nom, commune);

            // Le filtre commune de l'API distante est littéral : une faute de frappe sur la
            // ville y ramène zéro résultat alors que l'école existe. On relance sans elle
            // plutôt que d'annoncer un échec.
            if (ok && results.Count == 0 && !string.IsNullOrWhiteSpace(commune))
            {
                var (ok2, results2, _) = await _reseau.SearchAsync(nom, null);
                if (ok2 && results2.Count > 0)
                    return (results2, Message(results2.Count, " — ville ignorée, vérifiez le code postal"), false);
            }

            if (!ok) return (new(), error ?? "Recherche impossible.", true);
            if (results.Count == 0)
                return (new(), "Aucun établissement trouvé. Vérifiez le nom ou saisissez les coordonnées manuellement.", true);

            return (results, Message(results.Count, ""), false);
        }

        private static string Message(int nombre, string suffixe) => nombre > 1
            ? $"{nombre} établissements possibles — vérifiez la sélection{suffixe}."
            : $"✓ Établissement trouvé — vérifiez les coordonnées{suffixe}.";

        /// <summary>Âge de la copie locale, à afficher : elle vieillit en silence.</summary>
        public string SuffixeFraicheur()
        {
            var date = Locale.DateTelechargement;
            if (date == null) return "";

            var jours = (int)(DateTime.Now - date.Value).TotalDays;
            return jours > 180
                ? $" — annuaire local du {date:dd/MM/yyyy}, pensez à l'actualiser"
                : $" — annuaire local du {date:dd/MM/yyyy}";
        }

        /// <summary>
        /// Retient ce que la saisie vient d'apprendre sur l'école, absent de l'annuaire officiel :
        /// le nom d'usage du médecin quand il diffère du nom officiel, et les coordonnées
        /// rectifiées à la main. Silencieux et sans risque : ne lève jamais.
        /// </summary>
        public void Apprendre(string saisieRecherche, EcoleAnnuaireResult? officiel,
                              string? email, string? telephone, string? adresse)
        {
            if (officiel == null || string.IsNullOrWhiteSpace(officiel.Uai)) return;

            try
            {
                // Nom d'usage : uniquement si la saisie ne retombe pas déjà sur l'officiel, sinon on
                // encombrerait la table d'alias inutiles à chaque recherche réussie.
                var saisieN   = EcoleLocaleService.Normaliser(saisieRecherche);
                var officielN = EcoleLocaleService.Normaliser(officiel.Nom);
                if (saisieN.Length > 2 && !officielN.Contains(saisieN, StringComparison.Ordinal))
                    Surcouche.EnregistrerAlias(saisieRecherche, officiel.Uai);

                Surcouche.EnregistrerCorrections(officiel, email, telephone, adresse, null);
            }
            catch { /* l'apprentissage est un bonus : il ne doit jamais empêcher l'enregistrement */ }
        }
    }
}
