using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MedCompanion.Services.Carte;
using MedCompanion.Services.Courriers;

namespace MedCompanion.Services.Sam
{
    /// <summary>
    /// Briefing clinique instantané (zéro appel IA, &lt; 20 ms) construit pour Sam à l'ouverture
    /// d'un dossier patient :
    ///  1. Lit d'abord la Carte du patient (famille, motif, scolarité, traitement, bilans, points ouverts).
    ///  2. Si la Carte est incomplète, complète automatiquement avec la Synthèse, la dernière note
    ///     et les résumés de bilans (repli identique à la démarche du médecin).
    ///  3. Produit deux niveaux :
    ///     - BriefingTempsReel (compact, ≤ 1 400 car.) pour Gemma 4 (V100) en cours de séance ;
    ///     - BriefingComplet (≤ 6 000 car.) pour Qwen 4 (5060 Ti) en fin de séance.
    /// </summary>
    public sealed class SamContexteDossier
    {
        public string BriefingTempsReel { get; init; } = "";
        public string BriefingComplet { get; init; } = "";
        public string ResumeSources { get; init; } = "";
        public bool CarteIncomplete { get; init; }
        public IReadOnlyList<string> ChampsManquants { get; init; } = Array.Empty<string>();
    }

    public static class SamContexteDossierService
    {
        private const int MaxBriefingTempsReel = 1400;
        private const int MaxBriefingComplet = 6000;

        public static SamContexteDossier Construire(string? dossierPatient)
        {
            if (string.IsNullOrWhiteSpace(dossierPatient) || !Directory.Exists(dossierPatient))
                return new SamContexteDossier { ResumeSources = "aucun dossier" };

            var sources = new List<string>();
            var sbCourt = new StringBuilder();
            bool carteIncomplete = false;
            var champsManquants = new List<string>();

            // 1. Lecture prioritaire de la Carte du patient
            try
            {
                var carte = new CartePatientService().Construire(
                    dossierPatient,
                    new CartePatientService.Suivi("", "", "", Array.Empty<(string, int, DateTime?)>()));

                champsManquants.AddRange(carte.ChampsManquants);
                bool familleVide = carte.Famille.Lignes.All(l => l.Vide);
                bool motifVide = carte.Motif.Lignes.All(l => l.Vide);
                carteIncomplete = familleVide || motifVide || carte.ChampsManquants.Count > 0;

                if (!string.IsNullOrWhiteSpace(carte.Scolarite) && !carte.ScolariteVide)
                    sbCourt.AppendLine($"Scolarité : {carte.Scolarite}");

                bool aDuContenuCarte = false;
                foreach (var bloc in new[] { carte.Famille, carte.Motif, carte.Traitement, carte.Bilans, carte.PointsOuverts })
                {
                    var lignes = bloc.Lignes
                        .Where(l => !l.Vide && !string.IsNullOrWhiteSpace(l.Valeur))
                        .Take(4)
                        .ToList();
                    if (lignes.Count == 0) continue;

                    aDuContenuCarte = true;
                    sbCourt.AppendLine($"{bloc.Titre} :");
                    foreach (var l in lignes)
                        sbCourt.AppendLine($"- {l.LibelleAvecDeuxPoints}{Tronquer(l.Valeur, 140)}");
                }

                if (aDuContenuCarte)
                    sources.Add(carteIncomplete ? "Carte (incomplète)" : "Carte");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SamContexte] Carte : {ex.Message}");
                carteIncomplete = true;
            }

            // 2. Contexte structuré complet (Carte + Synthèse + dernière note + résumés de bilans)
            ContexteCourrier? ctxComplet = null;
            try
            {
                ctxComplet = CourrierContexteService.Construire(dossierPatient);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SamContexte] ContexteCourrier : {ex.Message}");
            }

            // 3. Si la Carte est incomplète (ou très pauvre), on complète le briefing temps réel
            //    avec la Synthèse, la dernière note et le dernier résumé de bilan (plafonné pour la V100).
            if (ctxComplet != null && (carteIncomplete || sbCourt.Length < 180))
            {
                void AjouterExtrait(string cle, string titre, int maxLen, string sourceLabel)
                {
                    var section = ctxComplet.Sections.FirstOrDefault(s =>
                        string.Equals(s.Cle, cle, StringComparison.OrdinalIgnoreCase));
                    if (section == null || string.IsNullOrWhiteSpace(section.Contenu)) return;

                    if (sbCourt.Length < MaxBriefingTempsReel)
                    {
                        sbCourt.AppendLine($"{titre} :");
                        sbCourt.AppendLine(Tronquer(NettoyerMarkdown(section.Contenu), maxLen));
                        if (!sources.Contains(sourceLabel)) sources.Add(sourceLabel);
                    }
                }

                AjouterExtrait("synthese", "Synthèse (extrait)", 380, "Synthèse");
                AjouterExtrait("notes", "Dernière note (extrait)", 300, "Dernière note");
                AjouterExtrait("bilans", "Dernier bilan (extrait)", 260, "Bilan");
            }

            // 4. Construction du briefing complet pour Qwen 4 (fin de séance)
            var sbComplet = new StringBuilder();
            if (ctxComplet != null)
            {
                foreach (var sec in ctxComplet.Sections)
                {
                    if (string.IsNullOrWhiteSpace(sec.Contenu)) continue;
                    var reste = MaxBriefingComplet - sbComplet.Length;
                    if (reste <= 150) break;

                    sbComplet.AppendLine($"### {sec.Titre}");
                    sbComplet.AppendLine(Tronquer(sec.Contenu.Trim(), Math.Min(1500, reste - 60)));
                    sbComplet.AppendLine();
                }
            }

            var briefingCourt = Tronquer(sbCourt.ToString().Trim(), MaxBriefingTempsReel);
            var briefingComplet = sbComplet.Length > 0
                ? Tronquer(sbComplet.ToString().Trim(), MaxBriefingComplet)
                : briefingCourt;

            return new SamContexteDossier
            {
                BriefingTempsReel = briefingCourt,
                BriefingComplet = briefingComplet,
                ResumeSources = sources.Count > 0 ? string.Join(" + ", sources) : "dossier vierge",
                CarteIncomplete = carteIncomplete,
                ChampsManquants = champsManquants
            };
        }

        private static string NettoyerMarkdown(string texte)
        {
            var lignes = texte
                .Replace("\r", "")
                .Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("---"))
                .Take(12);
            return string.Join(" ", lignes);
        }

        private static string Tronquer(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
            return s[..Math.Max(0, max - 1)].TrimEnd() + "…";
        }
    }
}
