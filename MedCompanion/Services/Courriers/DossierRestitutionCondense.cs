using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MedCompanion.Services.Courriers
{
    /// <summary>La version condensée d'un dossier de restitution V2, la même pour tous les courriers.</summary>
    public record DossierV2Condense(
        string Chemin,
        DateTime DateCreation,
        bool EstComplet,
        string Texte,
        int BlocsRetenus,
        int BlocsRemplis,
        IReadOnlyList<string> Avertissements);

    /// <summary>
    /// Condense un dossier de restitution V2 (restitution_DossierInitial_*.md) pour un courrier,
    /// SANS IA (PLAN_COURRIERS_CONSULTATION.md §7) : on garde les conclusions de chaque partie et
    /// on laisse le détail.
    ///
    /// Ce que montrent les 39 dossiers au 26/10/2026, et qui fixe les règles :
    /// - 8 seulement sont rédigés (31-32 blocs remplis) ; les autres sont des brouillons entamés
    ///   ou vides (« _(à compléter)_ »). Un dossier n'est COMPLET — donc base du courrier — que si
    ///   sa synthèse diagnostique ou sa conclusion est remplie ; sinon seuls ses blocs remplis
    ///   servent, en complément.
    /// - Les sous-parties d'un bloc s'annoncent par une ligne « **Titre** » ou « **Titre** : valeur ».
    /// - Les blocs de synthèse, de projet et la conclusion sont souvent en JSON, avec ou sans
    ///   balises de code : le projet se condense alors sans IA (intro + objectifs).
    /// - L'âge et la classe du bloc Identification sont figés à la date du dossier : jamais repris.
    /// </summary>
    public static class DossierRestitutionCondense
    {
        private const int MaxBlocInconnu = 1500;
        private const int MaxBlocLibre = 3000;

        /// <summary>Le dossier V2 le plus récent du patient, condensé ; null s'il n'y en a pas.</summary>
        public static DossierV2Condense? Lire(string dossierPatient)
        {
            var chemin = Trouver(dossierPatient);
            return chemin == null ? null : Condenser(chemin);
        }

        public static string? Trouver(string dossierPatient)
        {
            try
            {
                return Directory.EnumerateDirectories(dossierPatient)
                    .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{4}$"))
                    .Select(d => Path.Combine(d, "restitutions"))
                    .Where(Directory.Exists)
                    .SelectMany(d => Directory.GetFiles(d, "restitution_DossierInitial_*.md"))
                    .OrderByDescending(File.GetLastWriteTime)
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        public static DossierV2Condense Condenser(string chemin)
        {
            var avertissements = new List<string>();
            var texte = File.ReadAllText(chemin, Encoding.UTF8).Replace("\r", "");

            // En-tête YAML : la date de création, puis on l'écarte.
            var dateCreation = File.GetCreationTime(chemin);
            var yaml = Regex.Match(texte, @"^﻿?---\n(.*?)\n---\n", RegexOptions.Singleline);
            if (yaml.Success)
            {
                var d = Regex.Match(yaml.Groups[1].Value, @"^date_creation:\s*(\S+)", RegexOptions.Multiline);
                if (d.Success && DateTime.TryParse(d.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dc))
                    dateCreation = dc;
                texte = texte[yaml.Length..];
            }

            var blocs = Decouper(texte);
            var remplis = blocs.Where(b => b.Rempli).ToList();
            var complet = remplis.Any(b => b.Id is "synthese_diag_s2" or "synthese_diag_s5" or "conclusion"
                                                or "synthese_diag" or "synthese_globale");

            var sb = new StringBuilder();
            var retenus = 0;
            foreach (var bloc in remplis)
            {
                var contenu = Condenser(bloc, avertissements);
                if (string.IsNullOrWhiteSpace(contenu)) continue;
                sb.AppendLine($"### {bloc.Titre}");
                sb.AppendLine(contenu.Trim());
                sb.AppendLine();
                retenus++;
            }

            return new DossierV2Condense(chemin, dateCreation, complet, sb.ToString().Trim(), retenus, remplis.Count, avertissements);
        }

        // ── Découpage ─────────────────────────────────────────────────────────

        private record Bloc(string Id, string Titre, string Corps)
        {
            public bool Rempli => Corps.Trim().Length > 40;
        }

        /// <summary>« ## Bloc — 🐛 Sphère 4 — Tempérament [carto_s4] » → id carto_s4, titre « Sphère 4 — Tempérament ».</summary>
        private static List<Bloc> Decouper(string texte)
        {
            var blocs = new List<Bloc>();
            string? id = null, titre = null;
            var corps = new StringBuilder();

            void Clore()
            {
                if (id != null)
                    blocs.Add(new Bloc(id, titre!, corps.ToString().Replace("_(à compléter)_", "").Trim()));
                corps.Clear();
            }

            foreach (var ligne in texte.Split('\n'))
            {
                if (ligne.StartsWith("## "))
                {
                    Clore();
                    var m = Regex.Match(ligne, @"^##\s+(?:Bloc\s+—\s+)?(.+?)\s*(?:\[([a-z0-9_]+)\])?\s*$");
                    titre = SansEmoji(m.Groups[1].Value).Trim();
                    id = m.Groups[2].Success ? m.Groups[2].Value : "§" + titre.ToLowerInvariant();
                    continue;
                }
                if (id != null) corps.AppendLine(ligne);
            }
            Clore();
            return blocs;
        }

        // ── Ce qu'on garde, bloc par bloc ─────────────────────────────────────

        private static string Condenser(Bloc bloc, List<string> avertissements)
        {
            switch (bloc.Id)
            {
                case "couverture":
                case "restitution_1page":     // adressé aux parents
                case "synthese_diag_s1":      // compréhension globale : reprise par la conclusion
                case "synthese_diag_s3":      // différentiels écartés
                case "synthese_diag_s4":      // intégration des cartographies
                case "§parcours de soins":    // le parcours détaillé
                    return "";

                case "patient_identification":
                    // La présentation porte l'âge et la classe du jour du dossier : périmés.
                    return Sousparties(bloc.Corps, "période d'évaluation", "date de restitution");

                case "patient_contexte_familial":
                    return Sousparties(bloc.Corps, "points à retenir") is { Length: > 0 } pr ? pr : Tronquer(bloc.Corps, 800);

                case "patient_antecedents":
                    return Sousparties(bloc.Corps, "antécédents médicaux", "antécédents développementaux",
                                       "antécédents familiaux", "suivi résumé", "bilans résumé");

                case "patient_motif":
                case "patient_situation_actuelle":
                case "synthese_diag_s5":
                    return Tronquer(bloc.Corps, MaxBlocLibre);

                case "env_edu_global":
                    return Tronquer(bloc.Corps, MaxBlocInconnu);

                case "synthese_diag_s2":
                    return Json(bloc, avertissements, null) ?? Tronquer(bloc.Corps, MaxBlocLibre);

                case "pt_s1":
                    return Json(bloc, avertissements, k => k != "engagement") ?? Tronquer(bloc.Corps, MaxBlocLibre);

                case "pt_s2": case "pt_s3": case "pt_s4":
                    return Json(bloc, avertissements, k => k is "intro" or "objectifs") ?? Tronquer(bloc.Corps, 1200);

                case "pt_s5":   // école : les aménagements servent un PAI
                    return Json(bloc, avertissements, k => k is "intro" or "objectifs" or "amenagements") ?? Tronquer(bloc.Corps, 1500);

                case "conclusion":
                    return Json(bloc, avertissements, k => k is not ("messageParents" or "engagement")) ?? Tronquer(bloc.Corps, MaxBlocLibre);
            }

            if (bloc.Id.StartsWith("carto_s"))
                return Sousparties(bloc.Corps, "profil global", "points d'attention", "niveau clinique");

            if (bloc.Id.StartsWith("env_edu_f"))
                return Sousparties(bloc.Corps, "niveau clinique");

            // Ancien format (12 blocs) : synthese_diag, synthese_globale, projet_therapeutique, bilan_final.
            if (bloc.Id is "synthese_diag" or "synthese_globale" or "projet_therapeutique" or "bilan_final")
                return Json(bloc, avertissements, null) ?? Tronquer(bloc.Corps, MaxBlocLibre);

            avertissements.Add($"Bloc inconnu « {bloc.Titre} » [{bloc.Id}] : repris en entier, tronqué.");
            return Json(bloc, avertissements, null) ?? Tronquer(bloc.Corps, MaxBlocInconnu);
        }

        /// <summary>
        /// Les sous-parties demandées (« **Points à retenir** » + ce qui suit, ou « **Niveau
        /// clinique** : valeur »), dans l'ordre du texte. La comparaison ignore casse et accents.
        /// </summary>
        private static string Sousparties(string corps, params string[] voulues)
        {
            var cibles = voulues.Select(Normaliser).ToList();
            var sb = new StringBuilder();
            string? courante = null;
            var contenu = new StringBuilder();

            void Clore()
            {
                if (courante != null && contenu.ToString().Trim().Length > 0)
                    sb.AppendLine($"{courante} : {Regex.Replace(contenu.ToString().Trim(), @"\n{2,}", "\n")}");
                contenu.Clear();
            }

            foreach (var ligne in corps.Split('\n'))
            {
                var m = Regex.Match(ligne.Trim(), @"^\*\*([^*]+?)\*\*\s*:?\s*(.*)$");
                if (m.Success)
                {
                    Clore();
                    var titre = m.Groups[1].Value.Trim().TrimEnd(':').Trim();
                    courante = cibles.Any(c => Normaliser(titre).StartsWith(c)) ? titre : null;
                    if (courante != null && m.Groups[2].Value.Length > 0) contenu.AppendLine(m.Groups[2].Value.Trim());
                    continue;
                }
                if (courante != null) contenu.AppendLine(ligne.TrimEnd());
            }
            Clore();
            return sb.ToString().Trim();
        }

        // ── JSON → texte ──────────────────────────────────────────────────────

        private static readonly Dictionary<string, string> Libelles = new()
        {
            ["intro"] = "", ["objectifs"] = "Objectifs", ["traitement"] = "Traitement",
            ["situationActuelle"] = "Situation actuelle", ["propositions"] = "Propositions",
            ["bilans"] = "Bilans", ["realises"] = "Réalisés", ["aEnvisager"] = "À envisager",
            ["surveillance"] = "Surveillance", ["suivi"] = "Suivi", ["amenagements"] = "Aménagements",
            ["forces"] = "Forces", ["resteOuvert"] = "Reste ouvert", ["feuilleDeRoute"] = "Feuille de route",
            ["prochainsRdv"] = "Prochains rendez-vous", ["coordination"] = "Coordination",
            ["label"] = "", ["certitude"] = "Certitude", ["elements"] = "Éléments",
        };

        /// <summary>Null si le bloc n'est pas du JSON : l'appelant le prend alors comme du texte.</summary>
        private static string? Json(Bloc bloc, List<string> avertissements, Func<string, bool>? garder)
        {
            var brut = Regex.Replace(bloc.Corps.Trim(), @"^```(?:json)?\s*|\s*```$", "").Trim();
            if (!(brut.StartsWith("{") || brut.StartsWith("["))) return null;
            try
            {
                using var doc = JsonDocument.Parse(brut);
                var sb = new StringBuilder();
                Aplatir(doc.RootElement, sb, 0, garder);
                return sb.ToString().Trim();
            }
            catch (JsonException)
            {
                avertissements.Add($"Bloc « {bloc.Titre} » : JSON illisible, repris comme texte.");
                return null;
            }
        }

        private static void Aplatir(JsonElement e, StringBuilder sb, int niveau, Func<string, bool>? garder)
        {
            var retrait = new string(' ', niveau * 2);
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    // Un diagnostic : « - TDAH (certitude : Élevée) : élément ; élément ».
                    if (e.TryGetProperty("label", out var label) && e.TryGetProperty("elements", out var elems))
                    {
                        var cert = e.TryGetProperty("certitude", out var c) ? $" (certitude : {c})" : "";
                        var liste = elems.ValueKind == JsonValueKind.Array
                            ? string.Join(" ; ", elems.EnumerateArray().Select(x => x.ToString())) : elems.ToString();
                        sb.AppendLine($"{retrait}- {label}{cert} : {liste}");
                        return;
                    }
                    foreach (var p in e.EnumerateObject())
                    {
                        if (niveau == 0 && garder != null && !garder(p.Name)) continue;
                        var lib = Libelles.TryGetValue(p.Name, out var l) ? l : Humaniser(p.Name);
                        if (p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                        {
                            var v = p.Value.ToString().Trim();
                            if (v.Length > 0) sb.AppendLine(lib.Length > 0 ? $"{retrait}{lib} : {v}" : $"{retrait}{v}");
                        }
                        else if (p.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                        {
                            if (Vide(p.Value)) continue;
                            if (lib.Length > 0) sb.AppendLine($"{retrait}{lib} :");
                            Aplatir(p.Value, sb, niveau + 1, null);
                        }
                    }
                    break;

                case JsonValueKind.Array:
                    foreach (var x in e.EnumerateArray())
                    {
                        if (x.ValueKind == JsonValueKind.String) { if (x.GetString()!.Trim().Length > 0) sb.AppendLine($"{retrait}- {x.GetString()!.Trim()}"); }
                        else if (x.ValueKind == JsonValueKind.Number) continue; // « modalites: [2, …] » : un compteur, pas une information
                        else Aplatir(x, sb, niveau, null);
                    }
                    break;

                case JsonValueKind.String:
                    sb.AppendLine($"{retrait}{e.GetString()}");
                    break;
            }
        }

        private static bool Vide(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Array => !e.EnumerateArray().Any(),
            JsonValueKind.Object => !e.EnumerateObject().Any(),
            _ => false
        };

        /// <summary>« axesPrioritaires » → « Axes prioritaires ».</summary>
        private static string Humaniser(string cle)
        {
            var s = Regex.Replace(cle, "([a-z])([A-Z])", "$1 $2").ToLowerInvariant();
            return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
        }

        // ── Utilitaires ───────────────────────────────────────────────────────

        private static string Normaliser(string s)
        {
            var d = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            return new string(d.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray())
                   .Replace('’', '\'');
        }

        private static string SansEmoji(string s)
            => Regex.Replace(s, @"[\p{Cs}\p{So}️‍]", "").Trim();

        public static string Tronquer(string s, int max)
        {
            s = s.Trim();
            return s.Length <= max ? s : s[..max].TrimEnd() + " […]";
        }
    }
}
