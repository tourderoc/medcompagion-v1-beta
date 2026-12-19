using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MedCompanion.Services.LLM;

namespace MedCompanion.Services.Sam
{
    /// <summary>
    /// Intelligence de Sam (mémoire incrémentale anti-débordement) :
    ///  - En séance (temps réel) : appelle Gemma 4 sur la Tesla V100 par petits tronçons
    ///    (notes déjà prises + nouveau tronçon seulement → toujours &lt; 800 tokens, jamais de débordement),
    ///    avec enable_thinking=false pour éviter que Gemma ne consomme son budget dans reasoning_content.
    ///  - Le soir (fin de journée) : appelle Basalt Qwen 4 sur la RTX 5060 Ti pour rédiger un résumé
    ///    clinique structuré propre sur les séances restées sans note.
    /// </summary>
    public sealed class SamAnalyseService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

        public sealed record ResultatTroncon(
            List<string> NouveauxPoints,
            List<SamAnticipation> Anticipations,
            bool FinDeSeance,
            string DetailFinSeance,
            string ServeurUtilise);

        public sealed record ResultatNoteSuivi(
            string MarkdownNote,
            List<string> Puces,
            List<SamVerbatimItem> Verbatim,
            string ServeurUtilise);

        private const string PromptTroncon = """
            Tu es Sam, l'interne silencieux d'un pédopsychiatre. Tu reçois UNIQUEMENT le nouveau tronçon audio qui vient d'être entendu, ainsi que les notes déjà prises plus tôt dans la séance.
            Réponds STRICTEMENT par un objet JSON valide (aucun texte avant ou après) :
            {
              "nouveaux_points": ["fait clinique nouveau et court (max 15 mots)"],
              "anticipations": [
                { "type": "attestation_presence|courrier_ecg|courrier_ecole|courrier_reeducateur|rappel_mdph_rdv", "detail": "phrase courte", "texte": "2-3 points concrets pour pré-remplir le courrier" }
              ],
              "fin_de_seance": false,
              "detail_fin": ""
            }

            RÈGLES STRICTES :
            1. "nouveaux_points" : 0 à 3 puces très courtes UNIQUEMENT pour des faits cliniques NOUVEAUX présents dans le NOUVEAU TRONÇON (ne répète pas ce qui est déjà dans les notes prises). N'invente RIEN.
            2. UTILISE LE CONTEXTE DU DOSSIER UNIQUEMENT POUR COMPRENDRE ET RELATIVISER :
               - Ne recopie JAMAIS un fait ancien du contexte s'il n'est pas réellement abordé dans le NOUVEAU TRONÇON.
               - Relativise chaque propos selon l'ÂGE, la SCOLARITÉ, le CADRE DE VIE (ex. famille d'accueil, séparation) et le MOTIF DU SUIVI.
               - Ignore les digressions anodines sans portée clinique (ex. bricolage de Noël, jouets ordinaires, jeu symbolique normal chez un jeune enfant < 8 ans) : ne sur-pathologise JAMAIS.
               - En revanche, repère ce qui touche le motif ou le contexte (ex. repérage temporel, visites/appels parentaux, sommeil, humeur, scolarité, traitement, tolérance, ou réponse à un « point ouvert » comme médecin traitant / bilan en attente).
               - Si le tronçon ne contient que du bavardage ou du jeu ordinaire sans portée clinique, mets [].
            3. "anticipations" : 0 à 2 éléments max, UNIQUEMENT sur demande ou décision EXPLICITE dans le nouveau tronçon (jamais si nié) :
               - "attestation_presence" : attestation de présence / justificatif employeur ou école.
               - "courrier_ecg" : ECG ou avis cardiologique avant traitement.
               - "courrier_ecole" : courrier école, maîtresse, médecin scolaire, PAI, PAP, aménagements.
               - "courrier_reeducateur" : bilan/suivi orthophoniste, psychomotricien, ergothérapeute, neuropsy.
               - "rappel_mdph_rdv" : dossier MDPH / AEEH ou date/délai du prochain rendez-vous.
            4. "fin_de_seance" : true UNIQUEMENT si le médecin et la famille sont clairement en train de conclure la consultation et se dire au revoir (« au revoir », « bonne journée », « à la prochaine », « je vous raccompagne », prise de congé après fixation du prochain RDV). Mets false si « au revoir » est simplement raconté dans une anecdote (ex. « il ne dit pas au revoir à la maîtresse »).
            """;

        private const string PromptResumeSoir = """
            Tu es Sam, l'interne silencieux d'un pédopsychiatre. La journée de consultations est terminée et le médecin n'a pas eu le temps d'écrire la note de cette séance.
            À partir des notes prises au fil de la séance et de la transcription brute, rédige un BROUILLON DE NOTE CLINIQUE structuré, sobre, fidèle et prêt à être relu puis validé par le médecin.

            RÈGLES STRICTES :
            1. N'invente AUCUN fait, symptôme, posologie, âge ou diagnostic qui ne figure pas dans la séance.
            2. Distingue clairement ce qui est rapporté par la famille / l'enfant de ce qui est évoqué comme conduite à tenir.
            3. Cite entre guillemets « … » tout chiffre sensible (posologie, durée, heure, score) tel qu'entendu.
            4. Si un passage est peu audible ou confus, omets-le ou indique « [passage peu audible] » sans deviner.
            5. Format Markdown sobre avec titres courts pertinents uniquement s'il y a matière (ex. ### Motif / Évolution, ### Vie quotidienne & scolarité, ### Traitement & tolérance, ### Conduite à tenir / Projets).
            6. Réponds uniquement par la note structurée, sans formule d'introduction ni de conclusion.
            """;

        /// <summary>
        /// Analyse incrémentale d'un SEUL nouveau tronçon sur la V100 (Gemma 4), avec les notes déjà
        /// synthétisées pour éviter les doublons. Ne démarre/redémarre jamais de serveur en séance.
        /// </summary>
        public async Task<(ResultatTroncon? resultat, string diagnostic)> AnalyserTronconAsync(
            IReadOnlyList<string> notesDejaPrises,
            string nouveauTroncon,
            string? prenomPatient,
            string? ageTexte,
            string? horaireRdv,
            string? contexteDossier = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(nouveauTroncon))
                return (null, "Tronçon vide.");

            var serveur = ChoisirServeurTempsReel();
            if (serveur == null)
                return (null, "Moteur V100/5060 Ti occupé ou arrêté (réessai au prochain tronçon).");

            var notesBloc = notesDejaPrises.Count == 0
                ? "(aucune note encore)"
                : string.Join("\n", notesDejaPrises.TakeLast(12).Select(n => $"- {n}"));

            // Sécurité anti-débordement absolue : un tronçon ne dépasse jamais ~2 500 caractères.
            var troncon = nouveauTroncon.Length > 2500 ? nouveauTroncon[^2500..] : nouveauTroncon;

            var identite = string.IsNullOrWhiteSpace(prenomPatient) ? "non précisé" : prenomPatient;
            if (!string.IsNullOrWhiteSpace(ageTexte))
                identite += $" ({ageTexte})";

            var blocContexte = string.IsNullOrWhiteSpace(contexteDossier)
                ? ""
                : $"CONTEXTE DU DOSSIER (pour comprendre et relativiser UNIQUEMENT — ne jamais recopier) :\n{contexteDossier}\n\n";

            var userMsg =
                $"Patient : {identite}" +
                (string.IsNullOrWhiteSpace(horaireRdv) ? "" : $" | Créneau agenda : {horaireRdv}") +
                $" | Heure actuelle : {DateTime.Now:HH'h'mm}\n\n" +
                blocContexte +
                $"NOTES DÉJÀ PRISES :\n{notesBloc}\n\n" +
                $"NOUVEAU TRONÇON ENTENDU :\n<<<\n{troncon}\n>>>";

            var (ok, brut, erreur) = await AppelerChatAsync(serveur, PromptTroncon, userMsg, maxTokens: 700, ct);
            if (!ok || string.IsNullOrWhiteSpace(brut))
            {
                var errMsg = $"Analyse {serveur.Nom} sans réponse ({erreur ?? "vide"})";
                SamStockageService.Journaliser($"⚠️ {errMsg}");
                return (null, errMsg);
            }

            var parsed = ParserResultatTroncon(brut, serveur.Nom);
            if (parsed == null)
            {
                SamStockageService.Journaliser($"⚠️ JSON Sam non reconnu depuis {serveur.Nom} ({brut.Length} car.).");
                return (null, $"Réponse non JSON ({serveur.Nom}) — réessai au prochain tronçon.");
            }

            return (parsed, $"Mis à jour à {DateTime.Now:HH'h'mm} ({serveur.Nom})");
        }

        /// <summary>
        /// Passe la consultation brute (notes incrémentales + transcription Whisper) dans Qwen 4 (5060 Ti)
        /// en utilisant le gabarit clinique de Consultation de suivi (prompt_suivi.txt) afin de produire
        /// immédiatement en fin de séance une note de suivi structurée « à confirmer » par le médecin.
        /// </summary>
        public async Task<(bool ok, ResultatNoteSuivi? resultat, string? erreur)> GenererNoteSuiviFinSeanceAsync(
            string patientNom,
            string ageTexte,
            DateTime dateSeance,
            IReadOnlyList<string> pointsTempsReel,
            string transcriptionBrute,
            string? contexteComplet = null,
            CancellationToken ct = default)
        {
            try
            {
                var serveur = LlamaCppServerManager.Principal is { IsRunning: true } p
                    ? p
                    : LlamaCppServerManager.V100 is { IsRunning: true } v ? v : null;

                if (serveur == null)
                {
                    var (ready, msg) = await LlamaCppServerManager.EnsureRunningAsync();
                    serveur = LlamaCppServerManager.Principal;
                    if (!ready && !serveur.IsRunning)
                        return (false, null, $"Moteur Qwen 4 indisponible ({msg}).");
                }

                // Charger le gabarit clinique de Consultation de suivi (Resources/Consultation/prompt_suivi.txt)
                var promptPath = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "Resources", "Consultation", "prompt_suivi.txt");

                string template = File.Exists(promptPath)
                    ? File.ReadAllText(promptPath, Encoding.UTF8)
                    : "";

                // Plafond de sécurité sur la transcription brute (~24 000 car. ≈ 6 000 tokens, très large sur 65K)
                var brut = (transcriptionBrute ?? "").Trim();
                if (brut.Length > 24000) brut = brut[^24000..];

                var blocSegment = new StringBuilder();
                blocSegment.AppendLine($"Patient : {patientNom}" + (string.IsNullOrWhiteSpace(ageTexte) ? "" : $" ({ageTexte})"));
                blocSegment.AppendLine($"Date de la consultation : {dateSeance:dd/MM/yyyy à HH'h'mm}");
                blocSegment.AppendLine("RAPPEL CLINIQUE SUR L'ÂGE : chez un jeune enfant (< 8 ans), le jeu symbolique, imaginaire (animaux, personnages, jouets) ou le fait de compter est un jeu normal — ne le qualifie jamais de discours désorganisé ni d'associations inhabituelles.");
                if (!string.IsNullOrWhiteSpace(contexteComplet))
                {
                    blocSegment.AppendLine();
                    blocSegment.AppendLine("===== CONTEXTE DU DOSSIER (pour comprendre et relativiser UNIQUEMENT — NE JAMAIS recopier un fait qui n'a pas été abordé dans l'échange du jour) =====");
                    blocSegment.AppendLine(contexteComplet.Trim());
                    blocSegment.AppendLine("===== FIN DU CONTEXTE DU DOSSIER =====");
                }
                blocSegment.AppendLine();
                blocSegment.AppendLine("===== ÉCHANGE DU JOUR (SEULE SOURCE AUTORISÉE POUR LA NOTE) =====");
                if (pointsTempsReel.Count > 0)
                {
                    blocSegment.AppendLine("Notes incrémentales relevées en séance :");
                    foreach (var pt in pointsTempsReel)
                        blocSegment.AppendLine($"- {pt}");
                }
                if (!string.IsNullOrWhiteSpace(brut))
                {
                    blocSegment.AppendLine();
                    blocSegment.AppendLine("Transcription brute de la consultation :");
                    blocSegment.AppendLine(brut);
                }

                string systemPrompt;
                string userPrompt;
                if (!string.IsNullOrWhiteSpace(template) && template.Contains("{SEGMENT}", StringComparison.Ordinal))
                {
                    systemPrompt = "Tu es Sam, l'interne silencieux d'un pédopsychiatre. Respecte strictement le format JSON demandé, sans texte ni balise markdown autour.";
                    userPrompt = template.Replace("{SEGMENT}", blocSegment.ToString());
                }
                else
                {
                    systemPrompt = """
                        Tu es pédopsychiatre. Extrais une note de consultation de suivi très concise au format JSON strict :
                        { "puces": ["..."], "verbatim": [{ "locuteur": "enfant|mère|père|autre", "citation": "..." }] }
                        3 à 6 puces cliniques maximum, style télégraphique, sans rien inventer ni sur-pathologiser le jeu d'un jeune enfant.
                        """;
                    userPrompt = blocSegment.ToString();
                }

                var (ok, reponse, erreur) = await AppelerChatAsync(serveur, systemPrompt, userPrompt, maxTokens: 1100, ct);
                if (!ok || string.IsNullOrWhiteSpace(reponse))
                    return (false, null, erreur ?? "Réponse vide du moteur Qwen 4.");

                var (puces, verbatim) = ParserSuiviJson(reponse);
                if (puces.Count == 0 && verbatim.Count == 0 && pointsTempsReel.Count > 0)
                {
                    // Si le JSON était mal formé mais qu'on a des points réels, ne pas jeter une vraie séance
                    if (!reponse.Contains("\"puces\"", StringComparison.OrdinalIgnoreCase))
                        puces.AddRange(pointsTempsReel.Take(6));
                }

                var markdown = FormaterNoteSuiviMarkdown(dateSeance, puces, verbatim);
                return (true, new ResultatNoteSuivi(markdown, puces, verbatim, serveur.Nom), null);
            }
            catch (Exception ex)
            {
                return (false, null, ex.Message);
            }
        }

        private static (List<string> puces, List<SamVerbatimItem> verbatim) ParserSuiviJson(string brut)
        {
            var puces = new List<string>();
            var verbatim = new List<SamVerbatimItem>();
            try
            {
                var debut = brut.IndexOf('{');
                var fin = brut.LastIndexOf('}');
                if (debut < 0 || fin <= debut) return (puces, verbatim);

                using var doc = JsonDocument.Parse(brut[debut..(fin + 1)]);
                if (doc.RootElement.TryGetProperty("puces", out var arrP) && arrP.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arrP.EnumerateArray())
                    {
                        var t = el.GetString()?.Trim().TrimStart('-', '•', ' ');
                        if (!string.IsNullOrWhiteSpace(t)) puces.Add(t);
                    }
                }
                if (doc.RootElement.TryGetProperty("verbatim", out var arrV) && arrV.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arrV.EnumerateArray())
                    {
                        var loc = el.TryGetProperty("locuteur", out var lEl) ? (lEl.GetString()?.Trim() ?? "autre") : "autre";
                        var cit = el.TryGetProperty("citation", out var cEl) ? (cEl.GetString()?.Trim() ?? "") : "";
                        if (!string.IsNullOrWhiteSpace(cit))
                            verbatim.Add(new SamVerbatimItem { Locuteur = loc, Citation = cit });
                    }
                }
            }
            catch { }
            return (puces, verbatim);
        }

        public static string FormaterNoteSuiviMarkdown(
            DateTime dateSeance,
            IReadOnlyList<string> puces,
            IReadOnlyList<SamVerbatimItem> verbatim)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Consultation de suivi — {dateSeance:dd/MM/yyyy}");
            sb.AppendLine();

            if (puces.Count > 0)
            {
                foreach (var p in puces)
                    sb.AppendLine($"- {p.Trim().TrimStart('-', '•', ' ')}");
            }
            else if (verbatim.Count == 0)
            {
                sb.AppendLine("- RAS — aucun élément clinique particulier relevé lors de l'échange.");
            }

            if (verbatim.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Verbatim");
                foreach (var v in verbatim)
                {
                    var loc = string.IsNullOrWhiteSpace(v.Locuteur) ? "autre" : v.Locuteur;
                    var locTitre = char.ToUpperInvariant(loc[0]) + (loc.Length > 1 ? loc[1..] : "");
                    sb.AppendLine($"- {locTitre} : « {v.Citation.Trim()} »");
                }
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Rédaction du brouillon structuré en fin de journée (sur la 5060 Ti / Basalt Qwen 4 en priorité).
        /// </summary>
        public async Task<(bool ok, string resume, string? erreur)> GenererBrouillonSoirAsync(
            SamSeanceEnAttente seance,
            CancellationToken ct = default)
        {
            try
            {
                var (ready, msg) = await LlamaCppServerManager.EnsureRunningAsync();
                var serveur = LlamaCppServerManager.Principal;
                if (!ready && !serveur.IsRunning)
                {
                    if (LlamaCppServerManager.V100 is { IsRunning: true } v100)
                        serveur = v100;
                    else
                        return (false, "", $"Moteur local indisponible ({msg}).");
                }

                var contextePoints = seance.PointsTempsReel.Count > 0
                    ? "\n\nNotes incrémentales déjà prises par Sam en séance :\n- " + string.Join("\n- ", seance.PointsTempsReel)
                    : "";

                // Plafond de sécurité sur la transcription brute (~24 000 car. ≈ 6 000 tokens, très à l'aise sur 65K)
                var brut = seance.TranscriptionBrute.Length > 24000
                    ? seance.TranscriptionBrute[^24000..]
                    : seance.TranscriptionBrute;

                var userMsg =
                    $"Patient : {seance.PatientNom}" +
                    (string.IsNullOrWhiteSpace(seance.AgeTexte) ? "" : $" ({seance.AgeTexte})") + "\n" +
                    $"Date de la consultation : {seance.DateSeance:dd/MM/yyyy à HH'h'mm}" +
                    contextePoints + "\n\n" +
                    $"Transcription brute de la consultation :\n<<<\n{brut}\n>>>";

                var (ok, texte, erreur) = await AppelerChatAsync(serveur, PromptResumeSoir, userMsg, maxTokens: 1800, ct);
                if (!ok || string.IsNullOrWhiteSpace(texte))
                    return (false, "", erreur ?? "Réponse vide du moteur local.");

                return (true, NettoyerReponseMarkdown(texte), null);
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
        }

        private static LlamaCppServeur? ChoisirServeurTempsReel()
        {
            if (LlamaCppServerManager.V100 is { IsRunning: true, Etat: EtatMoteurLlm.Pret } v100)
                return v100;

            if (LlamaCppServerManager.Principal is { IsRunning: true, Etat: EtatMoteurLlm.Pret } principal)
                return principal;

            return null;
        }

        private static async Task<(bool ok, string? content, string? erreur)> AppelerChatAsync(
            LlamaCppServeur serveur,
            string systemPrompt,
            string userPrompt,
            int maxTokens,
            CancellationToken ct)
        {
            try
            {
                using var _ = serveur.SuivreRequete();

                // Couper la réflexion sur Basalt (Qwen 4) ET llama-server (Gemma 4 sur V100) :
                // sans ça, Gemma 4 peut dépenser le budget dans reasoning_content et rendre content vide.
                object payload = new
                {
                    messages = new[]
                    {
                        new { role = "system", content = systemPrompt },
                        new { role = "user", content = userPrompt }
                    },
                    temperature = 0.15,
                    max_tokens = maxTokens,
                    stream = false,
                    chat_template_kwargs = new { enable_thinking = false }
                };

                var json = JsonSerializer.Serialize(payload);
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{serveur.BaseUrl}/v1/chat/completions")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };

                using var resp = await Http.SendAsync(req, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                    return (false, null, $"HTTP {(int)resp.StatusCode}");

                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                    return (false, null, "choices vide");

                var message = choices[0].GetProperty("message");
                var content = message.TryGetProperty("content", out var cEl) ? cEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(content) && message.TryGetProperty("reasoning_content", out var rEl))
                    content = rEl.GetString();

                return (true, content, null);
            }
            catch (Exception ex)
            {
                return (false, null, ex.Message);
            }
        }

        private static ResultatTroncon? ParserResultatTroncon(string brut, string serveurNom)
        {
            try
            {
                var debut = brut.IndexOf('{');
                var fin = brut.LastIndexOf('}');
                if (debut < 0 || fin <= debut) return null;

                using var doc = JsonDocument.Parse(brut[debut..(fin + 1)]);
                var points = new List<string>();

                if (doc.RootElement.TryGetProperty("nouveaux_points", out var arrPoints) && arrPoints.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arrPoints.EnumerateArray())
                    {
                        var t = el.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(t)) points.Add(t);
                    }
                }
                else if (doc.RootElement.TryGetProperty("points_cles", out var arrLegacy) && arrLegacy.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arrLegacy.EnumerateArray())
                    {
                        var t = el.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(t)) points.Add(t);
                    }
                }

                var anticipations = new List<SamAnticipation>();
                if (doc.RootElement.TryGetProperty("anticipations", out var arrAnt) && arrAnt.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arrAnt.EnumerateArray())
                    {
                        var typeStr = (el.TryGetProperty("type", out var tp) ? tp.GetString() : "")?.Trim().ToLowerInvariant() ?? "";
                        var detail = (el.TryGetProperty("detail", out var dt) ? dt.GetString() : "")?.Trim() ?? "";
                        var texte = (el.TryGetProperty("texte", out var tx) ? tx.GetString() : "")?.Trim() ?? "";

                        var ant = ConstruireAnticipation(typeStr, detail, texte);
                        if (ant != null && anticipations.All(a => a.Type != ant.Type))
                            anticipations.Add(ant);
                        if (anticipations.Count >= 3) break;
                    }
                }

                bool finSeance = doc.RootElement.TryGetProperty("fin_de_seance", out var fEl)
                                 && fEl.ValueKind == JsonValueKind.True;
                string detailFin = doc.RootElement.TryGetProperty("detail_fin", out var dfEl)
                    ? (dfEl.GetString()?.Trim() ?? "")
                    : "";

                return new ResultatTroncon(points.Take(4).ToList(), anticipations, finSeance, detailFin, serveurNom);
            }
            catch
            {
                return null;
            }
        }

        private static SamAnticipation? ConstruireAnticipation(string typeStr, string detail, string texte)
        {
            return typeStr switch
            {
                "attestation_presence" => new SamAnticipation
                {
                    Type = SamTypeAnticipation.AttestationPresence,
                    Icone = "📄",
                    Titre = "Attestation de présence",
                    Detail = string.IsNullOrWhiteSpace(detail) ? "Demandée pendant la séance" : detail,
                    TextePreRempli = texte
                },
                "courrier_ecg" => new SamAnticipation
                {
                    Type = SamTypeAnticipation.CourrierEcg,
                    Icone = "❤️",
                    Titre = "Courrier ECG / bilan cardiaque",
                    Detail = string.IsNullOrWhiteSpace(detail) ? "Bilan pré-thérapeutique évoqué" : detail,
                    TextePreRempli = texte
                },
                "courrier_ecole" => new SamAnticipation
                {
                    Type = SamTypeAnticipation.CourrierEcole,
                    Icone = "✉️",
                    Titre = "Courrier école / PAI-PAP",
                    Detail = string.IsNullOrWhiteSpace(detail) ? "Lien avec l'école évoqué" : detail,
                    DestinataireCle = "ecole",
                    TextePreRempli = string.IsNullOrWhiteSpace(texte) ? detail : texte
                },
                "courrier_reeducateur" => new SamAnticipation
                {
                    Type = SamTypeAnticipation.CourrierReeducateur,
                    Icone = "🧩",
                    Titre = "Courrier rééducateur / bilan",
                    Detail = string.IsNullOrWhiteSpace(detail) ? "Bilan ou suivi paramédical évoqué" : detail,
                    DestinataireCle = "reeducateur",
                    TextePreRempli = string.IsNullOrWhiteSpace(texte) ? detail : texte
                },
                "rappel_mdph_rdv" => new SamAnticipation
                {
                    Type = SamTypeAnticipation.RappelMdphOuRdv,
                    Icone = "📋",
                    Titre = "Rappel MDPH / prochain RDV",
                    Detail = string.IsNullOrWhiteSpace(detail) ? "Échéance évoquée en séance" : detail,
                    DestinataireCle = "mdph",
                    TextePreRempli = string.IsNullOrWhiteSpace(texte) ? detail : texte
                },
                _ => null
            };
        }

        private static string NettoyerReponseMarkdown(string s)
        {
            var t = s.Trim();
            t = Regex.Replace(t, @"^```(?:markdown|md)?\s*", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s*```$", "");
            return t.Trim();
        }
    }
}
