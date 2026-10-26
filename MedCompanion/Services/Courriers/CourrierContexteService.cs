using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.IO;
using System.Text;
using System.Text.Json;
using MedCompanion.Models;

namespace MedCompanion.Services.Courriers
{
    /// <summary>
    /// Les faits d'identité d'un courrier, lus dans patient.json AU MOMENT du courrier.
    ///
    /// Ils ne passent jamais par l'IA (PLAN_COURRIERS_CONSULTATION.md §5) : l'âge et la classe
    /// faux venaient des notes et des synthèses, qui portent ceux de l'époque. Le programme les
    /// pose lui-même dans l'en-tête et dans le texte de base, puis les vérifie après le modèle.
    /// </summary>
    public class FaitsPatient
    {
        public string Prenom { get; init; } = "";
        public string Nom { get; init; } = "";
        public string? Sexe { get; init; }
        public DateTime? DateNaissance { get; init; }
        public string? Classe { get; init; }
        public string? Ecole { get; init; }
        public DateTime? DateConfirmationScolarite { get; init; }

        public bool EstUneFille => Sexe != null && Sexe.Trim().StartsWith("F", StringComparison.OrdinalIgnoreCase);
        public bool EstUnGarcon => Sexe != null && (Sexe.Trim().StartsWith("H", StringComparison.OrdinalIgnoreCase)
                                                 || Sexe.Trim().StartsWith("M", StringComparison.OrdinalIgnoreCase));

        /// <summary>Âge en années révolues à la date donnée, ou null sans date de naissance.</summary>
        public int? AgeAnnees(DateTime aujourdhui)
        {
            if (DateNaissance is not { } dob) return null;
            var age = aujourdhui.Year - dob.Year;
            if (dob.Date > aujourdhui.AddYears(-age).Date) age--;
            return age;
        }

        /// <summary>« 7 ans », ou « 18 mois » avant deux ans ; null sans date de naissance.</summary>
        public string? AgeTexte(DateTime aujourdhui)
        {
            if (DateNaissance is not { } dob) return null;
            var annees = AgeAnnees(aujourdhui)!.Value;
            if (annees >= 2) return $"{annees} ans";
            var mois = (aujourdhui.Year - dob.Year) * 12 + aujourdhui.Month - dob.Month - (aujourdhui.Day < dob.Day ? 1 : 0);
            return $"{Math.Max(mois, 0)} mois";
        }

        public bool ScolariteAConfirmer(DateTime aujourdhui)
            => Scolarite.DoitConfirmer(DateConfirmationScolarite, aujourdhui);

        /// <summary>« CM2, école Jean Jaurès » ; vide si rien n'est renseigné.</summary>
        public string ScolariteTexte
        {
            get
            {
                var morceaux = new System.Collections.Generic.List<string>();
                if (!string.IsNullOrWhiteSpace(Classe)) morceaux.Add(Classe.Trim());
                if (!string.IsNullOrWhiteSpace(Ecole)) morceaux.Add(Ecole.Trim());
                return string.Join(", ", morceaux);
            }
        }
    }

    /// <summary>Une source du contexte (« Dossier de restitution du… », « 3 dernières notes… »).</summary>
    public record SourceContexte(string Cle, string Libelle);

    /// <summary>Un morceau du contexte, rattaché à sa source pour pouvoir la décocher.</summary>
    public record SectionContexte(string Cle, string Titre, string Contenu);

    /// <summary>Ce que Med lira pour un courrier personnalisé, et d'où cela vient.</summary>
    public record ContexteCourrier(
        bool AvecDossierV2,
        IReadOnlyList<SectionContexte> Sections,
        IReadOnlyList<SourceContexte> Sources,
        IReadOnlyList<string> Avertissements)
    {
        /// <summary>Tout le contexte.</summary>
        public string Texte => Composer(null);

        /// <summary>Le contexte limité aux sources retenues par le médecin (null : toutes).</summary>
        public string Composer(ICollection<string>? cles)
        {
            var sb = new StringBuilder();
            foreach (var s in Sections.Where(s => cles == null || cles.Contains(s.Cle)))
            {
                sb.AppendLine($"## {s.Titre}");
                sb.AppendLine(s.Contenu.Trim());
                sb.AppendLine();
            }
            return sb.ToString().Trim();
        }
    }

    /// <summary>
    /// Ce que Med lit pour écrire un courrier (PLAN_COURRIERS_CONSULTATION.md §6).
    /// - Les faits d'identité (<see cref="LireFaits"/>) : lus dans la fiche, jamais par l'IA.
    /// - Le contexte clinique (<see cref="Construire"/>), en deux cas :
    ///   avec un dossier de restitution V2 COMPLET, sa version condensée puis ce qui est venu après
    ///   sa date ; sans, la carte, la 1ère consultation, la synthèse, le projet, les résumés de
    ///   bilans et les dernières notes. Chaque élément porte sa date : le plus récent l'emporte.
    /// </summary>
    public static class CourrierContexteService
    {
        private const int MaxNote = 2500;
        private const int MaxNotes = 4;
        private const int MaxResumeBilan = 2500;
        private const int MaxResumesBilans = 4;
        private const int MaxSynthese = 6000;
        private const int MaxProjet = 5000;

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        public static ContexteCourrier Construire(string dossierPatient)
        {
            var sections = new List<SectionContexte>();
            var sources = new List<SourceContexte>();
            var alertes = new List<string>();

            void Section(string cle, string titre, string contenu)
            {
                if (!string.IsNullOrWhiteSpace(contenu)) sections.Add(new SectionContexte(cle, titre, contenu.Trim()));
            }
            void Source(string cle, string libelle) => sources.Add(new SourceContexte(cle, libelle));

            DossierV2Condense? v2 = null;
            try { v2 = DossierRestitutionCondense.Lire(dossierPatient); }
            catch (Exception ex) { alertes.Add($"Dossier de restitution illisible : {ex.Message}"); }
            if (v2 != null) alertes.AddRange(v2.Avertissements);

            var notes = Notes(dossierPatient);
            var bilans = ResumesBilans(dossierPatient);

            if (v2 is { EstComplet: true })
            {
                // ── Cas 1 : le dossier V2 complet, puis ce qui est venu après ──
                Section("v2", $"Dossier de restitution du {v2.DateCreation:dd/MM/yyyy} (version condensée)", v2.Texte);
                Source("v2", $"Dossier de restitution du {v2.DateCreation:dd/MM/yyyy} — {v2.BlocsRetenus} parties retenues sur {v2.BlocsRemplis}");

                var bilansApres = bilans.Where(b => b.entree > v2.DateCreation).Take(MaxResumesBilans).ToList();
                foreach (var b in bilansApres) Section("bilans", $"Résumé de document du {b.date:dd/MM/yyyy} : {b.titre}", b.texte);
                if (bilansApres.Count > 0) Source("bilans", $"{Pluriel(bilansApres.Count, "résumé de bilan postérieur", "résumés de bilans postérieurs")}");

                var notesApres = notes.Where(n => n.date > v2.DateCreation).Take(MaxNotes).OrderBy(n => n.date).ToList();
                foreach (var n in notesApres) Section("notes", $"Note du {n.date:dd/MM/yyyy}", n.texte);
                Source(notesApres.Count > 0 ? "notes" : "", notesApres.Count > 0
                    ? $"{Pluriel(notesApres.Count, "note postérieure", "notes postérieures")} ({Dates(notesApres.Select(n => n.date))})"
                    : "Aucune note postérieure au dossier");
            }
            else
            {
                // ── Cas 2 : sans dossier V2 complet ──
                var carte = TexteCarte(dossierPatient);
                Section("carte", "Carte du patient", carte);
                if (carte.Length > 0) Source("carte", "Carte du patient");

                var premiere = new StringBuilder();
                foreach (var (cle, titre) in new[] { ("atcds", "Antécédents"), ("developpement", "Développement"),
                                                     ("grossesse_accouchement", "Grossesse et accouchement") })
                {
                    string? bloc = null;
                    try { bloc = MedCompanion.Services.Carte.CartePatientService.BlocPremiereConsultation(dossierPatient, cle); } catch { }
                    if (!string.IsNullOrWhiteSpace(bloc)) premiere.AppendLine($"{titre} : {DossierRestitutionCondense.Tronquer(bloc, 1500)}");
                }
                Section("premiere", "1ère consultation (extraits)", premiere.ToString());
                if (premiere.Length > 0) Source("premiere", "1ère consultation (antécédents, développement)");

                if (v2 != null && v2.BlocsRetenus > 0)
                {
                    Section("brouillon", $"Dossier de restitution du {v2.DateCreation:dd/MM/yyyy} — brouillon, parties rédigées", v2.Texte);
                    Source("brouillon", $"Brouillon de dossier de restitution ({v2.BlocsRetenus} parties rédigées)");
                }

                if (Lire(Path.Combine(dossierPatient, "synthese", "synthese.md")) is { } synthese)
                {
                    Section("synthese", $"Synthèse du patient (mise à jour le {synthese.date:dd/MM/yyyy})", DossierRestitutionCondense.Tronquer(synthese.texte, MaxSynthese));
                    Source("synthese", $"Synthèse du {synthese.date:dd/MM/yyyy}");
                }

                if (PlusRecent(Path.Combine(dossierPatient, "projet_therapeutique"), "*.md") is { } chProjet && Lire(chProjet) is { } projet)
                {
                    var texte = Regex.Replace(projet.texte, @"<!--.*?-->", "", RegexOptions.Singleline);
                    Section("projet", $"Projet thérapeutique du {projet.date:dd/MM/yyyy}", DossierRestitutionCondense.Tronquer(texte, MaxProjet));
                    Source("projet", $"Projet thérapeutique du {projet.date:dd/MM/yyyy}");
                }

                var bilansRetenus = bilans.Take(MaxResumesBilans).ToList();
                foreach (var b in bilansRetenus) Section("bilans", $"Résumé de document du {b.date:dd/MM/yyyy} : {b.titre}", b.texte);
                if (bilansRetenus.Count > 0) Source("bilans", Pluriel(bilansRetenus.Count, "résumé de bilan", "résumés de bilans"));

                var dernieres = notes.Take(MaxNotes).OrderBy(n => n.date).ToList();
                foreach (var n in dernieres) Section("notes", $"Note du {n.date:dd/MM/yyyy}", n.texte);
                if (dernieres.Count > 0)
                    Source("notes", $"{Pluriel(dernieres.Count, "dernière note", "dernières notes")} ({Dates(dernieres.Select(n => n.date))})");
            }

            if (sections.Count == 0) alertes.Add("Rien à lire dans le dossier : le courrier ne pourra s'appuyer que sur ce que vous écrivez.");
            return new ContexteCourrier(v2 is { EstComplet: true }, sections, sources, alertes);
        }

        // ── Sources ───────────────────────────────────────────────────────────

        /// <summary>Les notes datées, plus récentes d'abord ; absences et rendez-vous déplacés exclus.</summary>
        private static List<(DateTime date, string texte)> Notes(string dossierPatient)
        {
            var res = new List<(DateTime, string)>();
            foreach (var chemin in FichiersAnnees(dossierPatient, "notes", "*.md"))
            {
                if (Regex.IsMatch(Path.GetFileName(chemin), @"_(absence|absence_excusee|rdv_deplace)\.md$")) continue;
                if (Lire(chemin) is not { } note || note.texte.Length == 0) continue;
                var date = DateDuNom(Path.GetFileName(chemin)) ?? note.date;
                res.Add((date, DossierRestitutionCondense.Tronquer(note.texte, MaxNote)));
            }
            return res.OrderByDescending(n => n.Item1).ToList();
        }

        /// <summary>
        /// Les résumés (syntheses_documents) des bilans, plus récents d'abord. « entree » est la
        /// date où le résumé a été fait — l'entrée du document dans le dossier — et sert à dire
        /// s'il est postérieur au dossier V2 ; « date » est celle du document.
        /// </summary>
        private static List<(DateTime date, DateTime entree, string titre, string texte)> ResumesBilans(string dossierPatient)
        {
            var res = new List<(DateTime, DateTime, string, string)>();
            foreach (var annee in Annees(dossierPatient))
            {
                var dir = Path.Combine(annee, "documents", "syntheses_documents");
                if (!Directory.Exists(dir)) continue;

                var bilansDir = Path.Combine(annee, "documents", "bilans");
                var bilans = Directory.Exists(bilansDir)
                    ? Directory.GetFiles(bilansDir).Select(Path.GetFileNameWithoutExtension).ToList()
                    : new List<string?>();

                foreach (var chemin in Directory.GetFiles(dir, "*.md"))
                {
                    var nom = Path.GetFileNameWithoutExtension(chemin);
                    var m = Regex.Match(nom, @"^(.*)_synthese(?:_(\d{8})_(\d{6}))?$");
                    var source = m.Success ? m.Groups[1].Value : nom;
                    var estBilan = bilans.Any(b => b != null && b.Equals(source, StringComparison.OrdinalIgnoreCase))
                                   || source.Contains("bilan", StringComparison.OrdinalIgnoreCase);
                    if (!estBilan) continue;
                    if (Lire(chemin) is not { } resume || resume.texte.Length == 0) continue;

                    var date = DateDuNom(source + ".md") ?? resume.date;
                    var entree = m.Success && m.Groups[2].Success
                                 && DateTime.TryParseExact(m.Groups[2].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e)
                        ? e : File.GetLastWriteTime(chemin);
                    var titre = Regex.Replace(source, @"^\d{4}-\d{2}-\d{2}_?", "").Replace('_', ' ').Replace('-', ' ').Trim();
                    res.Add((date, entree, titre, DossierRestitutionCondense.Tronquer(resume.texte, MaxResumeBilan)));
                }
            }
            return res.OrderByDescending(r => r.Item2).ToList();
        }

        /// <summary>
        /// La carte du patient en lignes : famille, motif, traitement, bilans, intervenants. Sa
        /// complétion depuis les notes a été validée par le médecin (info_patient/carte.json).
        /// </summary>
        private static string TexteCarte(string dossierPatient)
        {
            try
            {
                var carte = new MedCompanion.Services.Carte.CartePatientService().Construire(dossierPatient,
                    new MedCompanion.Services.Carte.CartePatientService.Suivi("", "", "", Array.Empty<(string, int, DateTime?)>()));
                var sb = new StringBuilder();
                foreach (var bloc in new[] { carte.Famille, carte.Motif, carte.Traitement, carte.Bilans, carte.Autour })
                {
                    var lignes = bloc.Lignes.Where(l => !l.Vide && l.Valeur.Trim().Length > 0).ToList();
                    if (lignes.Count == 0) continue;
                    sb.AppendLine($"{bloc.Titre} :");
                    foreach (var l in lignes) sb.AppendLine($"- {l.LibelleAvecDeuxPoints}{l.Valeur}");
                }
                return sb.ToString().Trim();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CourrierContexte] Carte : {ex.Message}");
                return "";
            }
        }

        // ── Utilitaires ───────────────────────────────────────────────────────

        private static IEnumerable<string> Annees(string dossierPatient)
        {
            try
            {
                return Directory.EnumerateDirectories(dossierPatient)
                    .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{4}$")).ToList();
            }
            catch { return Array.Empty<string>(); }
        }

        private static IEnumerable<string> FichiersAnnees(string dossierPatient, string sousDossier, string motif)
            => Annees(dossierPatient).Select(a => Path.Combine(a, sousDossier)).Where(Directory.Exists)
                                     .SelectMany(d => Directory.GetFiles(d, motif));

        private static string? PlusRecent(string dossier, string motif)
            => Directory.Exists(dossier) ? Directory.GetFiles(dossier, motif).OrderByDescending(File.GetLastWriteTime).FirstOrDefault() : null;

        /// <summary>Le texte sans en-tête YAML, et sa date (YAML « date: », sinon le fichier).</summary>
        private static (DateTime date, string texte)? Lire(string chemin)
        {
            try
            {
                if (!File.Exists(chemin)) return null;
                var texte = File.ReadAllText(chemin, Encoding.UTF8).Replace("\r", "");
                var date = File.GetLastWriteTime(chemin);
                var yaml = Regex.Match(texte, @"^﻿?---\n(.*?)\n---\n", RegexOptions.Singleline);
                if (yaml.Success)
                {
                    var d = Regex.Match(yaml.Groups[1].Value, @"^date(?:_redaction)?:\s*""?([^""\n]+)""?", RegexOptions.Multiline);
                    if (d.Success && DateTime.TryParse(d.Groups[1].Value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dy))
                        date = dy;
                    texte = texte[yaml.Length..];
                }
                return (date, texte.Trim());
            }
            catch { return null; }
        }

        /// <summary>« 2026-10-15_0946_suivi.md » → 15/10/2026 09:46 ; « 2026-04-03_bilan… » → 03/04/2026.</summary>
        private static DateTime? DateDuNom(string nom)
        {
            var m = Regex.Match(nom, @"^(\d{4}-\d{2}-\d{2})(?:_(\d{2})(\d{2}))?");
            if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return null;
            return m.Groups[2].Success ? d.AddHours(int.Parse(m.Groups[2].Value)).AddMinutes(int.Parse(m.Groups[3].Value)) : d;
        }

        private static string Dates(IEnumerable<DateTime> dates)
            => string.Join(", ", dates.Select(d => d.ToString("dd/MM/yyyy", Fr)));

        private static string Pluriel(int n, string un, string plusieurs) => n == 1 ? $"1 {un}" : $"{n} {plusieurs}";

        private static readonly JsonSerializerOptions _opts = new() { PropertyNameCaseInsensitive = true };

        private static string CheminFiche(string dossierPatient)
        {
            var chemin = Path.Combine(dossierPatient, "info_patient", "patient.json");
            return File.Exists(chemin) ? chemin : Path.Combine(dossierPatient, "patient.json");
        }

        /// <summary>
        /// Enregistre le sexe dans la fiche (« F » ou « H », comme la fiche administrative).
        ///
        /// Seul ce champ est modifié, dans le JSON tel qu'il est : patient.json a d'autres
        /// écrivains, et le désérialiser puis le réécrire en entier perdrait ce que
        /// <see cref="PatientMetadata"/> ne connaît pas.
        /// </summary>
        public static (bool success, string? error) EnregistrerSexe(string dossierPatient, string sexe)
        {
            try
            {
                var chemin = CheminFiche(dossierPatient);
                if (!File.Exists(chemin)) return (false, "Fiche du patient introuvable.");

                var noeud = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(chemin, Encoding.UTF8))
                            as System.Text.Json.Nodes.JsonObject;
                if (noeud == null) return (false, "Fiche du patient illisible.");

                noeud["Sexe"] = sexe;
                File.WriteAllText(chemin, noeud.ToJsonString(new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                }), new UTF8Encoding(false));
                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static (bool success, FaitsPatient? faits, string? error) LireFaits(string dossierPatient, PatientIndexEntry? repli = null)
        {
            try
            {
                var chemin = CheminFiche(dossierPatient); // ancienne structure : à la racine

                PatientMetadata? meta = null;
                if (File.Exists(chemin))
                    meta = JsonSerializer.Deserialize<PatientMetadata>(File.ReadAllText(chemin, Encoding.UTF8), _opts);

                if (meta == null && repli == null)
                    return (false, null, "Fiche du patient introuvable (info_patient/patient.json).");

                var dob = meta?.Dob ?? repli?.Dob;
                return (true, new FaitsPatient
                {
                    Prenom = meta?.Prenom is { Length: > 0 } p ? p : repli?.Prenom ?? "",
                    Nom = meta?.Nom is { Length: > 0 } n ? n : repli?.Nom ?? "",
                    Sexe = meta?.Sexe ?? repli?.Sexe,
                    DateNaissance = DateTime.TryParse(dob, out var d) ? d : null,
                    Classe = meta?.Classe,
                    Ecole = meta?.Ecole,
                    DateConfirmationScolarite = meta?.DateConfirmationScolarite
                }, null);
            }
            catch (Exception ex)
            {
                return (false, null, $"Fiche du patient illisible : {ex.Message}");
            }
        }
    }
}
