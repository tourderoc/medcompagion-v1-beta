using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MedCompanion.Services.Courriers
{
    /// <summary>Un courrier enregistré, tel que l'affiche l'intercalaire Courriers du dossier bleu.</summary>
    public class CourrierDossierItem
    {
        public DateTime Date { get; init; }
        public string DateTexte => Date.ToString("dd/MM/yyyy");
        public string Type { get; init; } = "Courrier";
        public string Destinataire { get; init; } = "";

        /// <summary>Le survol : destinataire, objet et début du corps.</summary>
        public string Resume { get; init; } = "";

        public string CheminMd { get; init; } = "";
        public string CheminDocx => Path.ChangeExtension(CheminMd, ".docx");
        public string CheminPdf => Path.ChangeExtension(CheminMd, ".pdf");
    }

    /// <summary>
    /// Les courriers du patient, toutes années confondues, quel que soit le mode qui les a écrits
    /// (Console ou Consultation : même format). Lecture seule, sans IA : le résumé du survol est
    /// le début du courrier, pas une synthèse.
    /// </summary>
    public static class CourriersDossierService
    {
        private const int LongueurResume = 320;

        /// <param name="prenom">Pour retirer le nom du patient de l'objet ; déduit du dossier s'il manque.</param>
        public static List<CourrierDossierItem> Lister(string dossierPatient, string? prenom = null)
        {
            var res = new List<CourrierDossierItem>();
            try
            {
                if (!Directory.Exists(dossierPatient)) return res;
                prenom = string.IsNullOrWhiteSpace(prenom) ? PrenomDuDossier(dossierPatient) : prenom.Trim();

                foreach (var annee in Directory.EnumerateDirectories(dossierPatient)
                                               .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{4}$")))
                {
                    var dir = Path.Combine(annee, "courriers");
                    if (!Directory.Exists(dir)) continue;
                    foreach (var md in Directory.GetFiles(dir, "*.md"))
                        if (Lire(md, prenom) is { } item) res.Add(item);
                }
            }
            catch { /* un dossier illisible ne doit pas casser l'onglet DOCS */ }
            return res.OrderByDescending(c => c.Date).ToList();
        }

        private static CourrierDossierItem? Lire(string chemin, string prenom)
        {
            string texte;
            try { texte = File.ReadAllText(chemin, Encoding.UTF8); } catch { return null; }

            var lignes = texte.Replace("\r", "").Split('\n').ToList();
            DateTime? date = null;

            // En-tête YAML : on y prend la date, puis on l'écarte.
            if (lignes.Count > 0 && lignes[0].Trim().TrimStart('﻿') == "---")
            {
                var fin = lignes.FindIndex(1, l => l.Trim() == "---");
                if (fin > 0)
                {
                    foreach (var l in lignes.Take(fin))
                    {
                        var m = Regex.Match(l, @"^date:\s*""?([^""]+)""?");
                        if (m.Success && DateTime.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                            date = d;
                    }
                    lignes = lignes.Skip(fin + 1).ToList();
                }
            }
            date ??= DateDuNom(Path.GetFileName(chemin)) ?? File.GetLastWriteTime(chemin);

            string destinataire = "", objet = "";
            var corps = new List<string>();
            foreach (var brute in lignes)
            {
                var l = brute.Trim();
                var a = Regex.Match(l, @"^À l'attention de\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                if (a.Success && destinataire.Length == 0) { destinataire = Emoji(a.Groups[1].Value).Trim(); continue; }
                var o = Regex.Match(l, @"^#*\s*\**\s*Objet\s*:\s*(.+?)\**$", RegexOptions.IgnoreCase);
                if (o.Success && objet.Length == 0) { objet = o.Groups[1].Value.Trim(); continue; }
                corps.Add(l);
            }

            if (destinataire.Length == 0 && objet.Length == 0 && corps.All(string.IsNullOrWhiteSpace)) return null;

            return new CourrierDossierItem
            {
                Date = date.Value,
                Type = objet.Length > 0 ? SansPatient(objet, prenom) : "Courrier",
                Destinataire = destinataire,
                Resume = Resumer(destinataire, objet, corps),
                CheminMd = chemin
            };
        }

        /// <summary>« Demande d'examen ORL – Livio, 5 ans » → « Demande d'examen ORL ».</summary>
        private static string SansPatient(string objet, string prenom)
        {
            if (prenom.Length == 0) return objet;
            var m = Regex.Match(objet, @"^(.+?)\s+[–—-]\s+(.+)$");
            return m.Success && m.Groups[2].Value.Contains(prenom, StringComparison.OrdinalIgnoreCase)
                ? m.Groups[1].Value.Trim()
                : objet;
        }

        /// <summary>Destinataire, objet, puis le début du corps sans la formule d'appel.</summary>
        private static string Resumer(string destinataire, string objet, List<string> corps)
        {
            var paragraphes = string.Join("\n", corps)
                .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
                .Select(p => Regex.Replace(p.Replace("**", "").Replace("*", ""), @"\s*\n\s*", " ").Trim())
                // Formules d'appel et finales : courtes et finies par une virgule.
                .Where(p => p.Length > 0 && !(p.EndsWith(",") && p.Length <= 40))
                .ToList();

            var debut = string.Join(" ", paragraphes);
            if (debut.Length > LongueurResume) debut = debut[..LongueurResume].TrimEnd() + "…";

            var sb = new StringBuilder();
            if (destinataire.Length > 0) sb.AppendLine($"À : {destinataire}");
            if (objet.Length > 0) sb.AppendLine($"Objet : {objet}");
            if (debut.Length > 0) { if (sb.Length > 0) sb.AppendLine(); sb.Append(debut); }
            return sb.ToString().Trim();
        }

        private static string Emoji(string texte)
            => Regex.Replace(texte, @"[\p{Cs}\p{So}️‍]", "");

        /// <summary>« 2026-10-15_1731_courrier.md » → 15/10/2026 17:31.</summary>
        private static DateTime? DateDuNom(string nom)
        {
            var m = Regex.Match(nom, @"^(\d{4}-\d{2}-\d{2})_(\d{2})(\d{2})");
            return m.Success && DateTime.TryParseExact($"{m.Groups[1].Value} {m.Groups[2].Value}:{m.Groups[3].Value}",
                       "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d : null;
        }

        /// <summary>« DUPONT_Yanis » → « Yanis ».</summary>
        private static string PrenomDuDossier(string dossier)
        {
            var nom = Path.GetFileName(dossier.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var i = nom.LastIndexOf('_');
            return i >= 0 && i < nom.Length - 1 ? nom[(i + 1)..] : "";
        }
    }
}
