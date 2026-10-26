using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MedCompanion.Models;
using MedCompanion.Services.LLM;

namespace MedCompanion.Services.Courriers
{
    /// <summary>
    /// La mémoire courrier (PLAN_COURRIERS_CONSULTATION.md, étape 5) : une fiche de règles
    /// d'écriture par destinataire, tirée des courriers que le médecin a notés, mise à jour le soir.
    /// Qwen la lit à chaque rédaction ; elle ne contient AUCUN fait de patient.
    ///
    /// Disque : Documents/MedCompanion/memoire_courriers/
    ///   fiches/&lt;destinataire&gt;.md      — la fiche en cours, une règle par ligne
    ///   historique/&lt;aaaa-mm-jj_hhmm&gt;/  — la fiche d'avant chaque mise à jour
    ///   barrees.json                    — règles barrées par le médecin : jamais réécrites
    ///   etat.json                       — courriers déjà appris (chemin + date de la note)
    ///   journal.md                      — ce qui a changé, soir après soir
    /// </summary>
    public class MemoireCourrierService
    {
        private const int CourriersParAppel = 6;
        private const int MaxRegles = 15;
        private const int MaxTexteCourrier = 3000;

        private static readonly JsonSerializerOptions Opts = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly string _racine;
        private readonly LetterRatingService _notes;
        private readonly ILLMService? _llm;
        private readonly EtapeModeleService? _etapes;
        private readonly SemaphoreSlim _verrou = new(1, 1);

        public MemoireCourrierService(string racineDocuments, LetterRatingService notes, ILLMService? llm, EtapeModeleService? etapes)
        {
            _racine = Path.Combine(racineDocuments, "memoire_courriers");
            _notes = notes;
            _llm = llm;
            _etapes = etapes;
        }

        public string Racine => _racine;
        private string DossierFiches => Path.Combine(_racine, "fiches");
        private string CheminEtat => Path.Combine(_racine, "etat.json");
        private string CheminBarrees => Path.Combine(_racine, "barrees.json");
        public string CheminJournal => Path.Combine(_racine, "journal.md");

        /// <summary>Un apprentissage tourne : on n'en lance pas un second.</summary>
        public bool EnCours { get; private set; }

        // ── Lecture (rédaction, fenêtre) ──────────────────────────────────────

        /// <summary>La fiche d'un destinataire, ou null s'il n'y en a pas encore.</summary>
        public string? Fiche(string cleDestinataire)
        {
            try
            {
                var chemin = Path.Combine(DossierFiches, Fichier(cleDestinataire));
                var texte = File.Exists(chemin) ? File.ReadAllText(chemin, Encoding.UTF8).Trim() : "";
                return texte.Length > 0 ? texte : null;
            }
            catch { return null; }
        }

        public List<string> Regles(string cleDestinataire)
            => (Fiche(cleDestinataire) ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("- ")).ToList();

        public List<string> DestinatairesAvecFiche()
        {
            try
            {
                return Directory.Exists(DossierFiches)
                    ? Directory.GetFiles(DossierFiches, "*.md").Select(Path.GetFileNameWithoutExtension).Where(n => n != null).Select(n => n!).ToList()
                    : new List<string>();
            }
            catch { return new List<string>(); }
        }

        public string Journal()
        {
            try { return File.Exists(CheminJournal) ? File.ReadAllText(CheminJournal, Encoding.UTF8) : ""; }
            catch { return ""; }
        }

        /// <summary>
        /// Barrer une règle : elle quitte la fiche et ne sera jamais réécrite. La fiche d'avant est
        /// gardée dans l'historique.
        /// </summary>
        public void Barrer(string cleDestinataire, string regle)
        {
            var barrees = LireBarrees();
            var sansCompteur = SansCompteur(regle);
            if (!barrees.TryGetValue(cleDestinataire, out var liste)) barrees[cleDestinataire] = liste = new List<string>();
            if (!liste.Contains(sansCompteur)) liste.Add(sansCompteur);
            Ecrire(CheminBarrees, JsonSerializer.Serialize(barrees, Opts));

            var fiche = Fiche(cleDestinataire) ?? "";
            var nouvelle = string.Join("\n", fiche.Split('\n').Where(l => SansCompteur(l.Trim()) != sansCompteur));
            Archiver(cleDestinataire, fiche);
            Ecrire(Path.Combine(DossierFiches, Fichier(cleDestinataire)), nouvelle.Trim() + "\n");
            Noter($"{Libelle(cleDestinataire)} : règle barrée par le médecin — « {sansCompteur} »");
        }

        /// <summary>Revient à la fiche d'avant la dernière mise à jour.</summary>
        public bool RevenirVersionPrecedente(string cleDestinataire)
        {
            var hist = Path.Combine(_racine, "historique");
            if (!Directory.Exists(hist)) return false;
            var derniere = Directory.GetDirectories(hist).OrderByDescending(d => d)
                .Select(d => Path.Combine(d, Fichier(cleDestinataire))).FirstOrDefault(File.Exists);
            if (derniere == null) return false;
            var actuelle = Fiche(cleDestinataire) ?? "";
            var ancienne = File.ReadAllText(derniere, Encoding.UTF8);
            Ecrire(Path.Combine(DossierFiches, Fichier(cleDestinataire)), ancienne);
            File.Delete(derniere); // l'historique recule d'un cran
            if (actuelle.Length == 0) return true;
            Noter($"{Libelle(cleDestinataire)} : retour à la version précédente, à la demande du médecin");
            return true;
        }

        // ── Ce qui reste à apprendre ──────────────────────────────────────────

        /// <summary>
        /// Les courriers de la sélection (<see cref="ApprentissageCourriers.Selection"/>) pas encore
        /// appris, ou dont la note a changé depuis. Par destinataire.
        /// </summary>
        public Dictionary<string, List<(LetterRating note, DonneesApprentissage donnees)>> AApprendre()
        {
            var etat = LireEtat();
            return ApprentissageCourriers.Selection(_notes)
                .Where(x => !etat.TryGetValue(x.note.LetterPath, out var appris) || appris != Cle(x.note))
                .GroupBy(x => x.donnees.DestinataireCle)
                .ToDictionary(g => g.Key, g => g.ToList());
        }

        public bool RienAApprendre() => AApprendre().Count == 0;

        // ── L'apprentissage ───────────────────────────────────────────────────

        /// <summary>
        /// Met à jour la fiche de chaque destinataire qui a des courriers nouvellement notés.
        /// Rend un résumé (« École : +2 règles ») ou null s'il n'y avait rien à faire.
        /// </summary>
        public async Task<(bool success, string? resume, string? error)> ApprendreAsync(Action<string>? statut, CancellationToken ct)
        {
            if (_llm == null) return (false, null, "Pas de modèle disponible.");
            if (!await _verrou.WaitAsync(0)) return (false, null, "Un apprentissage est déjà en cours.");
            EnCours = true;
            try
            {
                var aFaire = AApprendre();
                if (aFaire.Count == 0) return (true, null, null);

                if (_etapes?.Affectation(EtapesConsultation.EtapeMemoireCourrier) is { } cible)
                {
                    statut?.Invoke($"⏳ Passage sur {cible.Model}...");
                    await _etapes.AssurerModeleAsync(EtapesConsultation.EtapeMemoireCourrier);
                }

                var etat = LireEtat();
                var barrees = LireBarrees();
                var resume = new List<string>();
                var horodatage = DateTime.Now.ToString("yyyy-MM-dd_HHmm");

                foreach (var (cle, courriers) in aFaire)
                {
                    ct.ThrowIfCancellationRequested();
                    var avant = Fiche(cle) ?? "";
                    var fiche = avant;
                    var interdits = barrees.GetValueOrDefault(cle) ?? new List<string>();

                    foreach (var lot in courriers.OrderBy(c => c.donnees.DateRedaction).Chunk(CourriersParAppel))
                    {
                        statut?.Invoke($"🧠 Mémoire courrier — {Libelle(cle)}...");
                        var (ok, nouvelle, erreur) = await MettreAJourAsync(cle, fiche, lot, interdits, ct);
                        if (!ok) return (false, resume.Count > 0 ? string.Join(" ; ", resume) : null, $"{Libelle(cle)} : {erreur}");
                        fiche = nouvelle;
                        foreach (var (note, _) in lot) etat[note.LetterPath] = Cle(note);
                    }

                    if (fiche.Trim() != avant.Trim())
                    {
                        Archiver(cle, avant, horodatage);
                        Ecrire(Path.Combine(DossierFiches, Fichier(cle)), fiche.Trim() + "\n");
                        var changement = Changement(avant, fiche);
                        resume.Add($"{Libelle(cle)} : {changement}");
                        Noter($"{Libelle(cle)} : {changement} ({courriers.Count} courrier(s) noté(s))", Diff(avant, fiche));
                    }
                    Ecrire(CheminEtat, JsonSerializer.Serialize(etat, Opts));
                }

                return (true, resume.Count > 0 ? string.Join(" ; ", resume) : "rien de nouveau", null);
            }
            catch (OperationCanceledException) { return (false, null, "Apprentissage interrompu."); }
            catch (Exception ex) { return (false, null, ex.Message); }
            finally
            {
                EnCours = false;
                _verrou.Release();
            }
        }

        private const string Consigne =
            "Tu tiens la mémoire d'écriture d'un pédopsychiatre : comment il veut ses courriers adressés à un destinataire donné.\n" +
            "Tu reçois la fiche actuelle (des règles) et des courriers qu'il vient de noter. Pour chacun : ce qu'il voulait dire, " +
            "le BROUILLON de l'assistant, sa VERSION FINALE après ses corrections, sa NOTE sur 5 et sa REMARQUE éventuelle.\n" +
            "Mets la fiche à jour : des règles courtes, générales, sur la façon d'écrire à ce destinataire — ton, longueur, " +
            "structure, formules d'appel et finales, ce qu'on dit et ce qu'on tait, vocabulaire, ce que le médecin corrige.\n" +
            "Règles :\n" +
            "1. JAMAIS de fait sur un patient : ni nom, ni prénom, ni âge, ni diagnostic d'un enfant précis, ni anecdote. " +
            "Une règle vaut pour tous les patients.\n" +
            "2. Une règle nouvelle n'entre que si au moins deux courriers la montrent, OU si elle découle d'une REMARQUE du médecin.\n" +
            "3. Les notes 4-5 montrent ce qu'il faut faire ; les notes 1-3 ce qu'il faut éviter ; l'écart entre le brouillon " +
            "et la version finale montre ce que le médecin corrige : c'est le plus instructif.\n" +
            "4. Garde les règles existantes, sauf si un courrier les contredit nettement ; augmente leur compteur quand un courrier les confirme.\n" +
            "5. Au plus 15 règles, les plus utiles d'abord.\n" +
            "Réponse : une règle par ligne, sous la forme « - <règle> (vu N fois) ». Rien d'autre. " +
            "S'il n'y a encore aucune règle à retenir, réponds exactement : AUCUNE";

        private async Task<(bool ok, string fiche, string? erreur)> MettreAJourAsync(
            string cle, string fiche, IEnumerable<(LetterRating note, DonneesApprentissage donnees)> lot,
            List<string> interdits, CancellationToken ct)
        {
            var noms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.AppendLine($"DESTINATAIRE : {Libelle(cle)}");
            sb.AppendLine();
            sb.AppendLine("FICHE ACTUELLE :");
            sb.AppendLine(string.IsNullOrWhiteSpace(fiche) ? "(vide)" : fiche.Trim());
            if (interdits.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("RÈGLES BARRÉES PAR LE MÉDECIN (ne jamais les écrire) :");
                foreach (var i in interdits) sb.AppendLine($"- {i}");
            }

            var n = 0;
            foreach (var (note, d) in lot)
            {
                n++;
                foreach (var mot in NomsDuPatient(note.LetterPath)) noms.Add(mot);
                var final = Corps(note.LetterPath);
                sb.AppendLine();
                sb.AppendLine($"=== COURRIER {n} — NOTE {note.Rating}/5 ===");
                if (!string.IsNullOrWhiteSpace(note.Comment)) sb.AppendLine($"REMARQUE DU MÉDECIN : {note.Comment!.Trim()}");
                if (!string.IsNullOrWhiteSpace(d.CeQueJeVeuxDire)) sb.AppendLine($"CE QU'IL VOULAIT DIRE : {d.CeQueJeVeuxDire.Trim()}");
                if (d.Options.Count > 0) sb.AppendLine("OPTIONS : " + string.Join(", ", d.Options.Select(o => $"{o.Key} = {o.Value}")));
                sb.AppendLine("BROUILLON DE L'ASSISTANT :");
                sb.AppendLine(Tronquer(d.BrouillonMed, MaxTexteCourrier));
                sb.AppendLine("VERSION FINALE DU MÉDECIN :");
                sb.AppendLine(Tronquer(final, MaxTexteCourrier));
            }

            var (ok, reponse, erreur) = await _llm!.ChatAsync(Consigne,
                new List<(string role, string content)> { ("user", sb.ToString()) }, maxTokens: 1500, cancellationToken: ct);
            if (!ok) return (false, fiche, erreur ?? "le modèle n'a pas répondu");
            if (reponse.Trim().StartsWith("AUCUNE", StringComparison.OrdinalIgnoreCase)) return (true, fiche, null);

            // Contrôles sans IA : une règle par ligne, aucun nom de patient, aucune règle barrée.
            var barrees = interdits.Select(Normaliser).ToHashSet();
            var regles = reponse.Replace("\r", "").Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("- ") || l.StartsWith("* "))
                .Select(l => "- " + l[2..].Trim())
                .Where(l => !noms.Any(nom => Regex.IsMatch(l, $@"(?<!\p{{L}}){Regex.Escape(nom)}(?!\p{{L}})", RegexOptions.IgnoreCase)))
                .Where(l => !barrees.Contains(Normaliser(SansCompteur(l))))
                .Take(MaxRegles)
                .ToList();

            // Une réponse sans aucune règle lisible ne doit pas effacer une fiche existante.
            return regles.Count == 0 && fiche.Trim().Length > 0
                ? (true, fiche, null)
                : (true, string.Join("\n", regles), null);
        }

        // ── Utilitaires ───────────────────────────────────────────────────────

        /// <summary>« NOM_Prenom » du dossier : les mots à ne jamais laisser dans une règle.</summary>
        private static IEnumerable<string> NomsDuPatient(string cheminMd)
        {
            var dossier = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(cheminMd)));
            var nom = dossier != null ? Path.GetFileName(dossier) : "";
            return Regex.Split(nom, @"[_\s-]+").Where(m => m.Length >= 3);
        }

        /// <summary>Le courrier enregistré, sans en-tête YAML.</summary>
        private static string Corps(string cheminMd)
        {
            try
            {
                var t = File.ReadAllText(cheminMd, Encoding.UTF8).Replace("\r", "");
                return Regex.Replace(t, @"^﻿?---\n.*?\n---\n", "", RegexOptions.Singleline).Trim();
            }
            catch { return ""; }
        }

        private static string Cle(LetterRating n) => $"{n.Rating}|{n.RatingDate:O}|{n.Comment}";

        private static string SansCompteur(string regle)
            => Regex.Replace(regle.Trim(), @"\s*\(vu \d+ fois?\)\s*$", "").TrimStart('-', '*', ' ').Trim();

        private static string Normaliser(string s) => Regex.Replace(s.ToLowerInvariant(), @"\s+", " ").Trim();

        private static string Changement(string avant, string apres)
        {
            var a = avant.Split('\n').Select(SansCompteur).Where(l => l.Length > 0).ToHashSet();
            var b = apres.Split('\n').Select(SansCompteur).Where(l => l.Length > 0).ToHashSet();
            var plus = b.Count(l => !a.Contains(l));
            var moins = a.Count(l => !b.Contains(l));
            return (plus, moins) switch
            {
                (0, 0) => "règles confirmées",
                (_, 0) => $"+{plus} règle{(plus > 1 ? "s" : "")}",
                (0, _) => $"−{moins} règle{(moins > 1 ? "s" : "")}",
                _ => $"+{plus} / −{moins} règles"
            };
        }

        private static string Diff(string avant, string apres)
        {
            var a = avant.Split('\n').Select(SansCompteur).Where(l => l.Length > 0).ToHashSet();
            var b = apres.Split('\n').Select(SansCompteur).Where(l => l.Length > 0).ToHashSet();
            var sb = new StringBuilder();
            foreach (var l in b.Where(l => !a.Contains(l))) sb.AppendLine($"  + {l}");
            foreach (var l in a.Where(l => !b.Contains(l))) sb.AppendLine($"  − {l}");
            return sb.ToString();
        }

        private void Archiver(string cle, string fiche, string? horodatage = null)
        {
            if (string.IsNullOrWhiteSpace(fiche)) return;
            var dir = Path.Combine(_racine, "historique", horodatage ?? DateTime.Now.ToString("yyyy-MM-dd_HHmmss"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, Fichier(cle)), fiche, new UTF8Encoding(false));
        }

        private void Noter(string ligne, string? detail = null)
        {
            try
            {
                Directory.CreateDirectory(_racine);
                File.AppendAllText(CheminJournal,
                    $"- {DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.GetCultureInfo("fr-FR"))} — {ligne}\n{detail ?? ""}",
                    new UTF8Encoding(false));
            }
            catch { }
        }

        private void Ecrire(string chemin, string contenu)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(chemin)!);
            File.WriteAllText(chemin, contenu, new UTF8Encoding(false));
        }

        private Dictionary<string, string> LireEtat()
        {
            try { return File.Exists(CheminEtat) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CheminEtat)) ?? new() : new(); }
            catch { return new(); }
        }

        private Dictionary<string, List<string>> LireBarrees()
        {
            try { return File.Exists(CheminBarrees) ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(CheminBarrees)) ?? new() : new(); }
            catch { return new(); }
        }

        /// <summary>Nom de fichier sûr pour une clé de destinataire (« autre », « ecole »…).</summary>
        private static string Fichier(string cle) => Regex.Replace(cle, @"[^\p{L}\p{N}_-]", "_") + ".md";

        public static string Libelle(string cle)
            => Destinataires.Tous.FirstOrDefault(d => d.Cle == cle)?.Libelle.Replace("…", "") ?? cle;

        private static string Tronquer(string s, int max) => s.Length <= max ? s : s[..max] + " […]";
    }
}
