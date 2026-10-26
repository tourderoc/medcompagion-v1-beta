using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MedCompanion.Services.Courriers
{
    /// <summary>Un courrier type : un texte de base validé par le médecin (PLAN_COURRIERS_CONSULTATION.md §2).</summary>
    public class CourrierType
    {
        public string Id { get; init; } = "";
        public int Ordre { get; init; }
        public string Libelle { get; init; } = "";

        /// <summary>Ligne « À l'attention de ».</summary>
        public string Destinataire { get; init; } = "";

        /// <summary>Objet, sans le nom du patient : le programme l'ajoute.</summary>
        public string Objet { get; init; } = "";

        /// <summary>Demande un « médicament envisagé » (obligatoire). Seul le cardio en a un.</summary>
        public bool DemandeMedicament { get; init; }

        /// <summary>
        /// Demande les antécédents du patient, pré-remplis depuis la 1ère consultation et relus
        /// par le médecin. Cardio, ophtalmo et ORL (décision du 26/10/2026) ; pas les bilans
        /// paramédicaux.
        /// </summary>
        public bool DemandeAntecedents { get; init; }

        /// <summary>Le cardio : un rappel s'affiche si les antécédents ne disent rien de cardiaque.</summary>
        public bool EstCardio => Id == "cardio_ecg";

        /// <summary>
        /// Corps du courrier, de la formule d'appel à la formule finale. Contient les marques
        /// remplies par <see cref="CourrierTypeRemplissage"/> : [Prénom], [âge] ans, [classe],
        /// {médicament envisagé}, {motif}, et les lignes conditionnelles ⟨TND⟩ / ⟨motif⟩.
        /// </summary>
        public string Corps { get; init; } = "";

        /// <summary>La case « exploration d'un TND (TSA) » change quelque chose à ce courrier.</summary>
        public bool ConnaitTnd => Corps.Contains(CourrierTypeRemplissage.MarqueTnd);
    }

    /// <summary>
    /// Les textes de base des courriers types, un fichier .md par type dans
    /// Documents/MedCompanion/courriers_types/.
    ///
    /// Un fichier par type, et pas un JSON unique : le médecin doit pouvoir relire et corriger un
    /// texte dans un éditeur sans toucher à des guillemets échappés. Au premier lancement, les six
    /// textes validés le 26/10/2026 (COURRIERS_TYPES_BROUILLON.md) y sont écrits ; un fichier déjà
    /// présent n'est jamais réécrit, puisqu'il porte peut-être une correction du médecin.
    /// </summary>
    public class CourriersTypesService
    {
        private readonly string _dossier;

        public CourriersTypesService(PathService pathService)
        {
            // À côté de patients/, comme bibliotheque/ et journee/.
            var racine = Path.GetDirectoryName(pathService.GetBasePatientsDirectory())
                         ?? pathService.GetBasePatientsDirectory();
            _dossier = Path.Combine(racine, "courriers_types");
        }

        public string Dossier => _dossier;

        public (bool success, List<CourrierType> types, string? error) Charger()
        {
            try
            {
                Directory.CreateDirectory(_dossier);
                foreach (var (nom, contenu) in TextesValides)
                {
                    var chemin = Path.Combine(_dossier, nom);
                    if (!File.Exists(chemin))
                        File.WriteAllText(chemin, contenu, new UTF8Encoding(false));
                }

                var types = Directory.GetFiles(_dossier, "*.md")
                    .Select(Lire)
                    .Where(t => t != null)
                    .Select(t => t!)
                    .OrderBy(t => t.Ordre).ThenBy(t => t.Libelle)
                    .ToList();
                return (true, types, null);
            }
            catch (Exception ex)
            {
                return (false, new List<CourrierType>(), $"Courriers types illisibles : {ex.Message}");
            }
        }

        /// <summary>Un en-tête « clé: valeur » entre deux lignes « --- », puis le corps.</summary>
        private static CourrierType? Lire(string chemin)
        {
            try
            {
                var lignes = File.ReadAllText(chemin, Encoding.UTF8).Replace("\r", "").Split('\n');
                if (lignes.Length < 3 || lignes[0].Trim() != "---") return null;

                var champs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int i = 1;
                for (; i < lignes.Length && lignes[i].Trim() != "---"; i++)
                {
                    var p = lignes[i].IndexOf(':');
                    if (p > 0) champs[lignes[i][..p].Trim()] = lignes[i][(p + 1)..].Trim();
                }
                if (i >= lignes.Length) return null;

                var corps = string.Join("\n", lignes.Skip(i + 1)).Trim();
                if (corps.Length == 0) return null;

                string Champ(string cle) => champs.TryGetValue(cle, out var v) ? v : "";
                var id = Champ("id").Length > 0 ? Champ("id") : Path.GetFileNameWithoutExtension(chemin);

                // Les fichiers écrits avant l'ajout de la clé « antecedents » ne la portent pas :
                // on retombe alors sur la décision du médecin, par type.
                var antecedents = champs.ContainsKey("antecedents")
                    ? Champ("antecedents").Equals("oui", StringComparison.OrdinalIgnoreCase)
                    : TypesAvecAntecedents.Contains(id);

                return new CourrierType
                {
                    Id = id,
                    DemandeAntecedents = antecedents,
                    Ordre = int.TryParse(Champ("ordre"), out var o) ? o : 99,
                    Libelle = Champ("libelle").Length > 0 ? Champ("libelle") : Path.GetFileNameWithoutExtension(chemin),
                    Destinataire = Champ("destinataire"),
                    Objet = Champ("objet"),
                    DemandeMedicament = Champ("medicament").Equals("oui", StringComparison.OrdinalIgnoreCase),
                    Corps = corps
                };
            }
            catch
            {
                return null;
            }
        }

        private static readonly HashSet<string> TypesAvecAntecedents =
            new() { "cardio_ecg", "examen_ophtalmologique", "examen_orl_audiogramme" };

        // ── Les six textes validés le 26/10/2026 ──────────────────────────────

        private static readonly (string nom, string contenu)[] TextesValides =
        {
            ("01_cardio_ecg.md", """
---
id: cardio_ecg
ordre: 1
libelle: Cardio + ECG
destinataire: Confrère cardiologue / pédiatre
objet: Demande d'examen cardiologique et d'ECG avant traitement
medicament: oui
---
Cher confrère,

Je vous adresse [Prénom], [âge] ans, ⟨motif⟩suivi dans le cadre de {motif}.

J'envisage l'instauration d'un traitement par {médicament envisagé}. Avant de débuter ce traitement, je vous remercie de bien vouloir réaliser le bilan préalable suivant :

- un électrocardiogramme (ECG) de repos ;
- un examen cardiovasculaire (auscultation, tension artérielle, fréquence cardiaque) ;
- votre avis sur l'absence de contre-indication cardiaque à ce traitement.

Ce bilan constitue le préalable de sécurité à l'initiation du traitement. Je vous remercie de me faire part de vos conclusions.

Je reste à votre disposition pour tout complément d'information.

Bien confraternellement,
"""),
            ("02_bilan_orthophonique.md", """
---
id: bilan_orthophonique
ordre: 2
libelle: Bilan orthophonique
destinataire: Orthophoniste
objet: Demande de bilan orthophonique
---
Madame, Monsieur,

Je vous adresse [Prénom], [âge] ans, scolarisé en [classe], pour un bilan orthophonique.

⟨motif⟩Motif de la demande : {motif}.
⟨TND⟩Ce bilan s'inscrit dans l'exploration d'un trouble du neurodéveloppement.

Je vous remercie de bien vouloir réaliser une évaluation du langage oral et, selon l'âge, du langage écrit, et de me transmettre vos conclusions ainsi que vos recommandations de prise en charge.

Je reste à votre disposition pour tout complément d'information.

Cordialement,
"""),
            ("03_bilan_orthoptique.md", """
---
id: bilan_orthoptique
ordre: 3
libelle: Bilan orthoptique
destinataire: Orthoptiste
objet: Demande de bilan orthoptique
---
Madame, Monsieur,

Je vous adresse [Prénom], [âge] ans, scolarisé en [classe], pour un bilan orthoptique complet.

⟨motif⟩Motif de la demande : {motif}.
⟨TND⟩Ce bilan s'inscrit dans l'exploration d'un trouble du neurodéveloppement.

Je vous remercie d'évaluer notamment :

- la vision binoculaire ;
- la convergence et l'accommodation ;
- l'oculomotricité (poursuites et saccades) ;

et de mettre en place, si nécessaire, une rééducation adaptée. Merci de me transmettre vos conclusions.

Cordialement,
"""),
            ("04_bilan_psychomoteur.md", """
---
id: bilan_psychomoteur
ordre: 4
libelle: Bilan psychomoteur
destinataire: Psychomotricien(ne)
objet: Demande de bilan psychomoteur
---
Madame, Monsieur,

Je vous adresse [Prénom], [âge] ans, scolarisé en [classe], pour un bilan psychomoteur.

⟨motif⟩Motif de la demande : {motif}.
⟨TND⟩Ce bilan s'inscrit dans l'exploration d'un trouble du neurodéveloppement.

Je vous remercie d'évaluer notamment :

- la motricité globale et fine, la coordination ;
- le graphisme ;
- le tonus et la régulation tonico-émotionnelle ;
- la latéralité et l'organisation spatio-temporelle ;

et de me transmettre vos conclusions ainsi que vos recommandations de prise en charge.

Cordialement,
"""),
            ("05_examen_ophtalmologique.md", """
---
id: examen_ophtalmologique
ordre: 5
libelle: Examen ophtalmologique
destinataire: Confrère ophtalmologiste
objet: Demande d'examen ophtalmologique
---
Cher confrère,

Je vous adresse [Prénom], [âge] ans, pour un examen ophtalmologique complet.

⟨TND⟩Dans le cadre de l'exploration d'un trouble du neurodéveloppement, il convient d'éliminer un trouble visuel associé.
⟨motif⟩Motif de la demande : {motif}.

Je vous remercie de bien vouloir réaliser :

- la mesure de l'acuité visuelle ;
- l'examen de la statique et de la motilité oculaires ;
- un fond d'œil.

Je vous remercie de me faire part de vos conclusions.

Bien confraternellement,
"""),
            ("06_examen_orl_audiogramme.md", """
---
id: examen_orl_audiogramme
ordre: 6
libelle: ORL avec audiogramme
destinataire: Confrère ORL
objet: Demande d'examen ORL avec audiogramme
---
Cher confrère,

Je vous adresse [Prénom], [âge] ans, pour un examen ORL avec bilan auditif.

⟨TND⟩Dans le cadre de l'exploration d'un trouble du neurodéveloppement, il convient d'éliminer un trouble auditif associé.
⟨motif⟩Motif de la demande : {motif}.

Je vous remercie de bien vouloir réaliser :

- un examen ORL ;
- un audiogramme.

Je vous remercie de me faire part de vos conclusions.

Bien confraternellement,
"""),
        };
    }
}
