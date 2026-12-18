using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MedCompanion.Services.Sam
{
    /// <summary>
    /// Stockage et hygiène des données de Sam (PLAN_SAM_INTERNE.md) :
    ///  - Opt-out par patient : {dossier}/info_patient/sam_exclu.flag
    ///  - Tampon éphémère de fin de journée : %AppData%/MedCompanion/sam_attente/*.json (supprimé dès rédaction du brouillon)
    ///  - Brouillons structurés non validés : {dossier}/{annee}/brouillons_sam/{yyyy-MM-dd_HHmm}_brouillon_sam.json
    ///  - Journal acoustique comparatif (micro / dB / mots, zéro texte patient) : %AppData%/MedCompanion/sam.log
    /// </summary>
    public sealed class SamStockageService
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static readonly object VerrouJournal = new();
        private const int MaxLignesJournal = 200;

        public static readonly string DossierAttente = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MedCompanion", "sam_attente");

        public static readonly string CheminJournal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MedCompanion", "sam.log");

        private readonly string _racinePatients;

        public SamStockageService(PathService? pathService = null)
        {
            _racinePatients = (pathService ?? new PathService()).GetBasePatientsDirectory();
        }

        // ── Opt-out par patient ──────────────────────────────────────────────

        private string CheminExclusion(string dossierPatient)
            => Path.Combine(_racinePatients, dossierPatient, "info_patient", "sam_exclu.flag");

        public bool EstExclu(string? dossierPatient)
        {
            if (string.IsNullOrWhiteSpace(dossierPatient)) return false;
            try { return File.Exists(CheminExclusion(dossierPatient)); }
            catch { return false; }
        }

        public void DefinirExclusion(string dossierPatient, bool exclu)
        {
            if (string.IsNullOrWhiteSpace(dossierPatient)) return;
            try
            {
                var p = CheminExclusion(dossierPatient);
                if (exclu)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.WriteAllText(p, $"Exclu le {DateTime.Now:yyyy-MM-dd HH:mm}\n", new UTF8Encoding(false));
                }
                else if (File.Exists(p))
                {
                    File.Delete(p);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SamStockage] Exclusion : {ex.Message}");
            }
        }

        // ── Tampon éphémère de fin de journée (supprimé après brouillon) ────

        public void EnregistrerSeanceEnAttente(SamSeanceEnAttente seance)
        {
            if (string.IsNullOrWhiteSpace(seance.PatientDossier) || string.IsNullOrWhiteSpace(seance.TranscriptionBrute))
                return;
            try
            {
                Directory.CreateDirectory(DossierAttente);
                var nom = $"{seance.DateSeance:yyyy-MM-dd_HHmm}_{NettoyerNom(seance.PatientDossier)}.json";
                var chemin = Path.Combine(DossierAttente, nom);
                seance.CheminFichier = chemin;
                File.WriteAllText(chemin, JsonSerializer.Serialize(seance, JsonOpts), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SamStockage] EnregistrerSeanceEnAttente : {ex.Message}");
            }
        }

        public List<SamSeanceEnAttente> ListerSeancesEnAttente()
        {
            var res = new List<SamSeanceEnAttente>();
            try
            {
                if (!Directory.Exists(DossierAttente)) return res;
                foreach (var f in Directory.EnumerateFiles(DossierAttente, "*.json").OrderBy(x => x))
                {
                    try
                    {
                        var s = JsonSerializer.Deserialize<SamSeanceEnAttente>(File.ReadAllText(f, Encoding.UTF8));
                        if (s != null)
                        {
                            s.CheminFichier = f;
                            res.Add(s);
                        }
                    }
                    catch { /* fichier corrompu ignoré */ }
                }
            }
            catch { }
            return res;
        }

        public static void SupprimerSeanceEnAttente(string? chemin)
        {
            if (string.IsNullOrWhiteSpace(chemin)) return;
            try { if (File.Exists(chemin)) File.Delete(chemin); } catch { }
        }

        // ── Brouillons structurés (isolés dans {dossier}/{annee}/brouillons_sam/) ──

        public string EnregistrerBrouillon(SamBrouillon brouillon)
        {
            var dir = Path.Combine(_racinePatients, brouillon.PatientDossier, brouillon.DateSeance.Year.ToString(), "brouillons_sam");
            Directory.CreateDirectory(dir);
            var nom = $"{brouillon.DateSeance:yyyy-MM-dd_HHmm}_brouillon_sam.json";
            var chemin = Path.Combine(dir, nom);
            int v = 2;
            while (File.Exists(chemin))
            {
                chemin = Path.Combine(dir, $"{brouillon.DateSeance:yyyy-MM-dd_HHmm}_brouillon_sam-v{v}.json");
                v++;
            }
            brouillon.CheminFichier = chemin;
            File.WriteAllText(chemin, JsonSerializer.Serialize(brouillon, JsonOpts), new UTF8Encoding(false));
            return chemin;
        }

        public List<SamBrouillon> ListerBrouillonsPatient(string? dossierPatient)
        {
            var res = new List<SamBrouillon>();
            if (string.IsNullOrWhiteSpace(dossierPatient)) return res;
            try
            {
                var racine = Path.Combine(_racinePatients, dossierPatient);
                if (!Directory.Exists(racine)) return res;
                foreach (var dirAnnee in Directory.EnumerateDirectories(racine))
                {
                    var dirBrouillons = Path.Combine(dirAnnee, "brouillons_sam");
                    if (!Directory.Exists(dirBrouillons)) continue;
                    foreach (var f in Directory.EnumerateFiles(dirBrouillons, "*.json"))
                    {
                        try
                        {
                            var b = JsonSerializer.Deserialize<SamBrouillon>(File.ReadAllText(f, Encoding.UTF8));
                            if (b != null)
                            {
                                b.CheminFichier = f;
                                res.Add(b);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return res.OrderByDescending(b => b.DateSeance).ToList();
        }

        /// <summary>Inventaire rapide de tous les brouillons non validés (pour Élise).</summary>
        public List<SamBrouillon> ListerTousBrouillonsEnAttente()
        {
            var res = new List<SamBrouillon>();
            try
            {
                if (!Directory.Exists(_racinePatients)) return res;
                foreach (var dossier in Directory.EnumerateDirectories(_racinePatients))
                {
                    var nomDossier = Path.GetFileName(dossier);
                    res.AddRange(ListerBrouillonsPatient(nomDossier));
                }
            }
            catch { }
            return res.OrderByDescending(b => b.DateSeance).ToList();
        }

        public static void SupprimerBrouillon(SamBrouillon brouillon)
        {
            if (string.IsNullOrWhiteSpace(brouillon.CheminFichier)) return;
            try { if (File.Exists(brouillon.CheminFichier)) File.Delete(brouillon.CheminFichier); } catch { }
        }

        /// <summary>
        /// Valide un brouillon de Sam : crée la vraie note officielle datée du jour de la séance
        /// dans {dossier}/{annee}/notes/{yyyy-MM-dd_HHmm}_note.md puis supprime le brouillon.
        /// </summary>
        public (bool ok, string message, string? cheminNote) ValiderBrouillonEnNote(SamBrouillon brouillon, string texteFinal)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(texteFinal))
                    return (false, "Le texte de la note est vide.", null);

                var dirNotes = Path.Combine(_racinePatients, brouillon.PatientDossier, brouillon.DateSeance.Year.ToString(), "notes");
                Directory.CreateDirectory(dirNotes);

                var suffixe = brouillon.EstFormatSuivi ? "suivi" : "note";
                var baseNom = $"{brouillon.DateSeance:yyyy-MM-dd_HHmm}_{suffixe}.md";
                var chemin = Path.Combine(dirNotes, baseNom);
                int v = 2;
                while (File.Exists(chemin))
                {
                    chemin = Path.Combine(dirNotes, $"{brouillon.DateSeance:yyyy-MM-dd_HHmm}_{suffixe}-v{v}.md");
                    v++;
                }

                var sb = new StringBuilder();
                sb.AppendLine("---");
                sb.AppendLine($"patient: \"{brouillon.PatientNom}\"");
                sb.AppendLine($"date: \"{brouillon.DateSeance:yyyy-MM-ddTHH:mm}\"");
                if (brouillon.EstFormatSuivi)
                {
                    sb.AppendLine("type: \"consultation-suivi\"");
                    sb.AppendLine("source: \"MedCompanion\"");
                }
                else
                {
                    sb.AppendLine($"title: \"Consultation du {brouillon.DateSeance:dd/MM/yyyy}\"");
                    sb.AppendLine("source: \"MedCompanion-Sam\"");
                    sb.AppendLine("type: \"note-structuree\"");
                    sb.AppendLine("version: \"1\"");
                }
                sb.AppendLine("---");
                sb.AppendLine();
                sb.AppendLine(texteFinal.Trim());

                File.WriteAllText(chemin, sb.ToString(), Encoding.UTF8);
                SupprimerBrouillon(brouillon);
                Journaliser($"✅ Brouillon validé en note officielle ({brouillon.DateSeance:dd/MM HH:mm}).");
                return (true, $"Note enregistrée ({brouillon.DateSeance:dd/MM/yyyy à HH'h'mm}).", chemin);
            }
            catch (Exception ex)
            {
                return (false, $"Erreur enregistrement : {ex.Message}", null);
            }
        }

        // ── Journal acoustique & activité (zéro donnée patient) ─────────────

        public static void Journaliser(string message)
        {
            try
            {
                lock (VerrouJournal)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CheminJournal)!);
                    var ligne = $"{DateTime.Now:dd/MM/yyyy HH:mm:ss} | {message}";
                    File.AppendAllText(CheminJournal, ligne + Environment.NewLine, new UTF8Encoding(false));

                    var lignes = File.ReadAllLines(CheminJournal, Encoding.UTF8);
                    if (lignes.Length > MaxLignesJournal)
                        File.WriteAllLines(CheminJournal, lignes.Skip(lignes.Length - MaxLignesJournal), new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public static string LireJournal(int nbLignes = 15)
        {
            try
            {
                lock (VerrouJournal)
                {
                    if (!File.Exists(CheminJournal))
                        return "Aucune séance Sam enregistrée pour le moment.";
                    var lignes = File.ReadAllLines(CheminJournal, Encoding.UTF8)
                        .Where(l => !string.IsNullOrWhiteSpace(l))
                        .TakeLast(nbLignes)
                        .Reverse()
                        .ToList();
                    return lignes.Count == 0
                        ? "Aucune séance Sam enregistrée pour le moment."
                        : string.Join(Environment.NewLine, lignes);
                }
            }
            catch
            {
                return "Journal Sam temporairement illisible.";
            }
        }

        private static string NettoyerNom(string s)
        {
            var invalides = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
                sb.Append(invalides.Contains(c) ? '_' : c);
            return sb.ToString();
        }
    }
}
