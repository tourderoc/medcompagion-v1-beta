using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MedCompanion.Models;

namespace MedCompanion.Services.Courriers
{
    /// <summary>
    /// Ce qu'un courrier de consultation apprend à Med (PLAN_COURRIERS_CONSULTATION.md, étapes 4 et 5),
    /// gardé à côté du courrier : « …_courrier.md.apprentissage.json ».
    ///
    /// Un fichier à part, et pas le .meta.json : le mode Console réécrit celui-ci en entier quand
    /// il note un courrier, et effacerait le brouillon de Med.
    /// </summary>
    public class DonneesApprentissage
    {
        /// <summary>« personnalise » ou « type ». Seuls les personnalisés comptent pour l'apprentissage.</summary>
        [JsonPropertyName("sorte")] public string Sorte { get; set; } = "personnalise";
        [JsonPropertyName("destinataire_cle")] public string DestinataireCle { get; set; } = "";
        [JsonPropertyName("destinataire")] public string Destinataire { get; set; } = "";
        [JsonPropertyName("a_l_attention_de")] public string ALAttention { get; set; } = "";
        [JsonPropertyName("objet")] public string Objet { get; set; } = "";
        [JsonPropertyName("ce_que_je_veux_dire")] public string CeQueJeVeuxDire { get; set; } = "";
        [JsonPropertyName("options")] public Dictionary<string, string> Options { get; set; } = new();

        /// <summary>
        /// La PREMIÈRE version de Med, avant toute correction ou retouche : l'écart avec le
        /// courrier enregistré est ce que le médecin corrige, ce qui apprend le plus.
        /// </summary>
        [JsonPropertyName("brouillon_med")] public string BrouillonMed { get; set; } = "";
        [JsonPropertyName("modele")] public string? Modele { get; set; }
        [JsonPropertyName("date_redaction")] public DateTime DateRedaction { get; set; } = DateTime.Now;

        [JsonIgnore] public bool EstPersonnalise => Sorte == "personnalise";
    }

    /// <summary>Un courrier à noter, pour le compteur du panneau Med et la liste (puis Élise).</summary>
    public record CourrierANoter(string CheminMd, string Patient, DateTime Date, string Objet, string Destinataire, string DestinataireCle);

    public static class ApprentissageCourriers
    {
        /// <summary>
        /// Courriers notés par destinataire au-delà desquels on ne demande plus de noter : un
        /// bon courrier de plus n'apprend presque rien. Par destinataire et non au total, sinon
        /// l'école remplirait tout et le juge resterait inconnu (décision du 26/10/2026).
        /// </summary>
        public const int QuotaParDestinataire = 15;

        /// <summary>Au-delà, le médecin ne se souvient plus assez du courrier pour le juger.</summary>
        public const int JoursRappel = 7;

        private static readonly JsonSerializerOptions Opts = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string Chemin(string cheminMd) => cheminMd + ".apprentissage.json";

        public static (bool success, string? error) Ecrire(string cheminMd, DonneesApprentissage donnees)
        {
            try
            {
                File.WriteAllText(Chemin(cheminMd), JsonSerializer.Serialize(donnees, Opts), new UTF8Encoding(false));
                return (true, null);
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static DonneesApprentissage? Lire(string cheminMd)
        {
            try
            {
                var chemin = Chemin(cheminMd);
                return File.Exists(chemin) ? JsonSerializer.Deserialize<DonneesApprentissage>(File.ReadAllText(chemin, Encoding.UTF8)) : null;
            }
            catch { return null; }
        }

        /// <summary>Courriers personnalisés notés, par destinataire.</summary>
        public static Dictionary<string, int> NotesParDestinataire(LetterRatingService notes)
        {
            var res = new Dictionary<string, int>();
            foreach (var n in notes.GetAllRatings().Where(n => n.Rating > 0))
                if (Lire(n.LetterPath) is { EstPersonnalise: true } d)
                    res[d.DestinataireCle] = res.GetValueOrDefault(d.DestinataireCle) + 1;
            return res;
        }

        /// <summary>
        /// Les courriers personnalisés des <see cref="JoursRappel"/> derniers jours, non notés, dont
        /// le destinataire n'a pas encore son quota. Les plus récents d'abord.
        /// </summary>
        public static List<CourrierANoter> ANoter(string racinePatients, LetterRatingService notes)
        {
            var res = new List<CourrierANoter>();
            var limite = DateTime.Now.AddDays(-JoursRappel);
            var parDestinataire = NotesParDestinataire(notes);
            try
            {
                foreach (var patient in Directory.EnumerateDirectories(racinePatients))
                    foreach (var annee in Directory.EnumerateDirectories(patient).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{4}$")))
                    {
                        var dir = Path.Combine(annee, "courriers");
                        if (!Directory.Exists(dir)) continue;
                        foreach (var json in Directory.EnumerateFiles(dir, "*.md.apprentissage.json"))
                        {
                            if (File.GetLastWriteTime(json) < limite) continue;
                            var md = json[..^".apprentissage.json".Length];
                            if (!File.Exists(md)) continue;
                            if (Lire(md) is not { EstPersonnalise: true } d || d.DateRedaction < limite) continue;
                            if (d.DestinataireCle == Destinataires.CleAutre) continue; // pas de fiche commune pour « Autre… »
                            if (notes.GetRatingForLetter(md) is { Rating: > 0 }) continue;
                            if (parDestinataire.GetValueOrDefault(d.DestinataireCle) >= QuotaParDestinataire) continue;
                            res.Add(new CourrierANoter(md, NomDuDossier(patient), d.DateRedaction, d.Objet, d.Destinataire, d.DestinataireCle));
                        }
                    }
            }
            catch { /* un dossier illisible ne doit pas bloquer le compteur */ }
            return res.OrderByDescending(c => c.Date).ToList();
        }

        /// <summary>
        /// Ce que la mémoire courrier lira (étape 5) : par destinataire, les
        /// <see cref="QuotaParDestinataire"/> courriers notés 4-5 les plus RÉCENTS — une bonne note
        /// donnée après le quota remplace ainsi la plus ancienne, et la mémoire suit le style — et
        /// tous les courriers notés 1-2, qui apprennent ce qu'il faut éviter. Un 3 ne compte que
        /// s'il porte une remarque (« à corriger ») : sans elle, il ne dit ni quoi garder ni quoi changer.
        /// </summary>
        public static List<(LetterRating note, DonneesApprentissage donnees)> Selection(LetterRatingService notes)
        {
            var notes45 = new List<(LetterRating, DonneesApprentissage)>();
            var notes12 = new List<(LetterRating, DonneesApprentissage)>();
            foreach (var n in notes.GetAllRatings())
            {
                if (n.Rating <= 0 || (n.Rating == 3 && string.IsNullOrWhiteSpace(n.Comment))) continue;
                if (Lire(n.LetterPath) is not { EstPersonnalise: true } d) continue;
                // « Autre… » mêle avocat, club, employeur : une fiche commune n'aurait pas de sens.
                if (d.DestinataireCle == Destinataires.CleAutre) continue;
                (n.Rating >= 4 ? notes45 : notes12).Add((n, d));
            }
            return notes45.GroupBy(x => x.Item2.DestinataireCle)
                          .SelectMany(g => g.OrderByDescending(x => x.Item2.DateRedaction).Take(QuotaParDestinataire))
                          .Concat(notes12)
                          .ToList();
        }

        /// <summary>« DUPONT_Yanis » → « Yanis DUPONT ».</summary>
        private static string NomDuDossier(string dossier)
        {
            var nom = Path.GetFileName(dossier);
            var i = nom.IndexOf('_');
            return i > 0 ? $"{nom[(i + 1)..].Replace('_', ' ')} {nom[..i]}" : nom;
        }
    }
}
