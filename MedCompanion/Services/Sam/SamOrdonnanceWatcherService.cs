using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Printing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using MedCompanion.Models;
using MedCompanion.Services.LLM;

namespace MedCompanion.Services.Sam
{
    public sealed class SamMedicamentExtrait
    {
        public string Nom { get; set; } = "";
        public string Posologie { get; set; } = "";
        public string Duree { get; set; } = "";
    }

    public sealed class SamOrdonnanceAnalyse
    {
        public bool EstOrdonnance { get; set; }
        public bool EstSecurisee { get; set; }
        public string PatientNomLu { get; set; } = "";
        public string PatientPrenomLu { get; set; } = "";
        public string DateNaissanceLue { get; set; } = "";
        public string DateOrdonnance { get; set; } = "";
        public List<SamMedicamentExtrait> Medicaments { get; set; } = new();
        public string ResumeCourt { get; set; } = "";
        public byte[] ImagePng { get; set; } = Array.Empty<byte>();
        public string ImprimanteNom { get; set; } = "";
        public string JobNom { get; set; } = "";
        public PatientIndexEntry? PatientPropose { get; set; }
        public bool CorrespondanceCertaine { get; set; }
        public string RaisonCorrespondance { get; set; } = "";
    }

    /// <summary>
    /// Surveillance silencieuse des impressions Doctolib (Option A) :
    ///  1. Garde en RAM uniquement (jamais sur disque) les 2 dernières captures d'écran de Doctolib
    ///     (toutes les 1,5 s, uniquement quand Doctolib est visible — dans le cadre Bureau ou en fenêtre séparée).
    ///  2. Surveille en lecture seule la file d'impression Windows des imprimantes physiques (ex. EPSON ET-3950).
    ///  3. Dès qu'une impression part alors que Doctolib vient d'être affiché, envoie la capture
    ///     à Qwen 4 Vision (5060 Ti) pour vérifier s'il s'agit bien d'une ordonnance (et si elle est sécurisée),
    ///     extraire l'identité patient + les molécules/posologies, puis vérifier la concordance avec l'index patients.
    ///  4. Ne classe jamais à l'aveugle : remonte un événement pour confirmation en 1 clic par le médecin.
    /// </summary>
    public sealed class SamOrdonnanceWatcherService : IDisposable
    {
        private const int IntervalleCaptureMs = 1500;
        private const int IntervalleSpouleurMs = 900;
        private const int AgeMaxCaptureSec = 14;
        private const int DelaiAntiDoublonSec = 10;
        private const int LargeurMaxVision = 1600;

        private static readonly string[] ImprimantesVirtuellesIgnorees =
        {
            "onenote", "xps", "print to pdf", "fax", "anydesk", "icanopee"
        };

        private const string PromptAnalyseOrdonnance = """
            Tu es Sam, assistant médical d'un pédopsychiatre. Examine cette capture d'écran prise au moment d'une impression depuis Doctolib.
            Réponds STRICTEMENT par un objet JSON valide (aucun texte avant ou après) :
            {
              "est_ordonnance": true,
              "est_securisee": true,
              "patient_nom": "NOM DE FAMILLE ou vide",
              "patient_prenom": "Prénom ou vide",
              "date_naissance": "JJ/MM/AAAA ou vide",
              "date_ordonnance": "JJ/MM/AAAA ou vide",
              "medicaments": [
                { "nom": "Nom + dosage exact (ex. Ritaline LP 20 mg)", "posologie": "posologie lisible", "duree": "ex. 28 jours" }
              ],
              "resume_court": "une phrase courte résumant la prescription"
            }

            RÈGLES STRICTES :
            1. "est_ordonnance" = true UNIQUEMENT si l'image montre clairement une ordonnance médicale / prescription (médicament(s), examen ou soin prescrit pour un patient). Mets false pour un agenda Doctolib, une liste de patients, une fiche administrative sans prescription, une facture, une feuille de soins, un courrier sans ordonnance, ou une boîte de dialogue qui masque tout le texte.
            2. "est_securisee" = true si tu repères une ordonnance sécurisée / stupéfiant : mention « ordonnance sécurisée », méthylphénidate (Ritaline, Quasym, Medikinet, Concerta, Methylphenidate), dosage ou durée écrits en toutes lettres, durée de 28 jours, ou mention des carrés/filigrane sécurisés.
            3. N'invente JAMAIS un nom de patient, une date de naissance ou un dosage : laisse "" si ce n'est pas clairement lisible.
            """;

        private readonly Func<byte[]?> _capturerBureauSiDoctolib;
        private readonly Func<PatientIndexEntry?> _obtenirPatientOuvert;
        private readonly PatientIndexService _patientIndex;
        private readonly ScreenCaptureService _screenCapture = new();

        private readonly object _verrouCapture = new();
        private byte[]? _captureRecente;
        private DateTime _dateCaptureRecente = DateTime.MinValue;
        private byte[]? _capturePrecedente;
        private DateTime _dateCapturePrecedente = DateTime.MinValue;

        private readonly HashSet<string> _jobsDejaVus = new(StringComparer.OrdinalIgnoreCase);
        private DateTime _dernierDeclenchement = DateTime.MinValue;
        private int _analyseEnCours;
        private bool _dispose;

        private System.Threading.Timer? _timerCapture;
        private System.Threading.Timer? _timerSpouleur;

        public event Action<SamOrdonnanceAnalyse>? OrdonnanceDetectee;
        public event Action<string>? Statut;

        public SamOrdonnanceWatcherService(
            Func<byte[]?> capturerBureauSiDoctolib,
            Func<PatientIndexEntry?> obtenirPatientOuvert,
            PatientIndexService patientIndex)
        {
            _capturerBureauSiDoctolib = capturerBureauSiDoctolib;
            _obtenirPatientOuvert = obtenirPatientOuvert;
            _patientIndex = patientIndex;
        }

        public void Demarrer()
        {
            if (_dispose) return;
            InitialiserJobsExistants();

            _timerCapture = new System.Threading.Timer(_ => CapturerDoctolibSiVisible(), null, 2000, IntervalleCaptureMs);
            _timerSpouleur = new System.Threading.Timer(_ => VerifierSpouleurImpression(), null, 1500, IntervalleSpouleurMs);
            SamStockageService.Journaliser("🖨️ Veille automatique ordonnances Doctolib (Option A) activée.");
        }

        public void Dispose()
        {
            if (_dispose) return;
            _dispose = true;
            _timerCapture?.Dispose();
            _timerSpouleur?.Dispose();
            _timerCapture = null;
            _timerSpouleur = null;
            lock (_verrouCapture)
            {
                _captureRecente = null;
                _capturePrecedente = null;
            }
        }

        /// <summary>
        /// Analyse manuelle (réutilisable depuis le bouton BureauCaptureOrdonnanceBtn) via Qwen 4 Vision.
        /// </summary>
        public async Task<SamOrdonnanceAnalyse?> AnalyserImageAsync(
            byte[] png,
            string imprimanteNom = "Capture manuelle",
            string jobNom = "",
            CancellationToken ct = default)
        {
            var analyse = await AppelerVisionOrdonnanceAsync(png, ct);
            if (analyse == null) return null;

            analyse.ImagePng = png;
            analyse.ImprimanteNom = imprimanteNom;
            analyse.JobNom = jobNom;
            RapprocherPatient(analyse);
            return analyse;
        }

        // ── 1. Tampon RAM glissant (2 captures max, jamais sur disque) ───────

        private void CapturerDoctolibSiVisible()
        {
            if (_dispose) return;
            try
            {
                if (!AppSettings.Load().SamCaptureOrdonnanceAuto)
                {
                    PurgerTamponSiExpire();
                    return;
                }

                byte[]? png = null;

                // Priorité 1 : Doctolib embarqué dans le cadre Bureau de MedCompanion
                try { png = _capturerBureauSiDoctolib(); } catch { }

                // Priorité 2 : fenêtre desktop Doctolib ouverte à côté (hors cadre Bureau)
                if (png == null || png.Length == 0)
                    png = CapturerFenetreDoctolibExterne();

                if (png != null && png.Length > 0)
                {
                    lock (_verrouCapture)
                    {
                        _capturePrecedente = _captureRecente;
                        _dateCapturePrecedente = _dateCaptureRecente;
                        _captureRecente = png;
                        _dateCaptureRecente = DateTime.Now;
                    }
                }
                else
                {
                    PurgerTamponSiExpire();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SamOrdonnance] Capture RAM : {ex.Message}");
            }
        }

        private void PurgerTamponSiExpire()
        {
            lock (_verrouCapture)
            {
                if (_captureRecente != null && (DateTime.Now - _dateCaptureRecente).TotalSeconds > AgeMaxCaptureSec)
                {
                    _captureRecente = null;
                    _dateCaptureRecente = DateTime.MinValue;
                }
                if (_capturePrecedente != null && (DateTime.Now - _dateCapturePrecedente).TotalSeconds > AgeMaxCaptureSec)
                {
                    _capturePrecedente = null;
                    _dateCapturePrecedente = DateTime.MinValue;
                }
            }
        }

        private byte[]? CapturerFenetreDoctolibExterne()
        {
            try
            {
                // N'enregistrer la capture externe QUE si la fenêtre active au premier plan est bien Doctolib
                // (évite de capturer MedCompanion ou un lecteur PDF quand vous imprimez une ordonnance faite dans Med).
                var fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || !IsWindowVisible(fg) || IsIconic(fg))
                    return null;

                GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid == 0) return null;

                using var proc = Process.GetProcessById((int)fgPid);
                if (!string.Equals(proc.ProcessName, "Doctolib", StringComparison.OrdinalIgnoreCase))
                    return null;

                if (!GetWindowRect(fg, out var r)) return null;
                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (w < 300 || h < 300) return null;

                return _screenCapture.CaptureRegion(new Rect(Math.Max(0, r.Left), Math.Max(0, r.Top), w, h));
            }
            catch { }
            return null;
        }

        private static bool EstImpressionInterneMed(string? jobNom)
        {
            if (string.IsNullOrWhiteSpace(jobNom)) return false;
            var n = jobNom.ToLowerInvariant();
            return n.Contains("med_")
                || n.Contains("medcompanion")
                || n.Contains("ordonnance_securisee")
                || n.Contains("ordonnance_biologie")
                || n.Contains("ordonnance_ide")
                || n.Contains("ordonnance_med");
        }

        // ── 2. Surveillance lecture seule du spouleur Windows ────────────────

        private void InitialiserJobsExistants()
        {
            try
            {
                using var server = new LocalPrintServer();
                foreach (var queue in server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local }))
                {
                    try
                    {
                        if (EstImprimanteVirtuelle(queue.Name)) continue;
                        queue.Refresh();
                        foreach (var job in queue.GetPrintJobInfoCollection())
                            _jobsDejaVus.Add($"{queue.Name}#{job.JobIdentifier}");
                    }
                    catch { }
                    finally { queue.Dispose(); }
                }
            }
            catch { }
        }

        private void VerifierSpouleurImpression()
        {
            if (_dispose) return;
            if (!AppSettings.Load().SamCaptureOrdonnanceAuto) return;

            string? nouvelleImprimante = null;
            string? nouveauJobNom = null;

            try
            {
                using var server = new LocalPrintServer();
                foreach (var queue in server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local }))
                {
                    try
                    {
                        if (EstImprimanteVirtuelle(queue.Name)) continue;
                        queue.Refresh();
                        if (queue.NumberOfJobs <= 0) continue;

                        foreach (var job in queue.GetPrintJobInfoCollection())
                        {
                            var cle = $"{queue.Name}#{job.JobIdentifier}";
                            if (_jobsDejaVus.Add(cle))
                            {
                                nouvelleImprimante = queue.Name;
                                nouveauJobNom = job.Name ?? "";
                            }
                        }
                    }
                    catch { }
                    finally { queue.Dispose(); }
                }

                if (_jobsDejaVus.Count > 300)
                    _jobsDejaVus.Clear();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SamOrdonnance] Spouleur : {ex.Message}");
                return;
            }

            if (nouvelleImprimante == null) return;

            // Ignorer les impressions qui proviennent déjà de MedCompanion (déjà archivées dans le dossier)
            if (EstImpressionInterneMed(nouveauJobNom))
            {
                SamStockageService.Journaliser($"🖨️ Impression interne Med ignorée ({nouveauJobNom}).");
                return;
            }

            // Anti-rebond (ex. impression en 2 exemplaires)
            if ((DateTime.Now - _dernierDeclenchement).TotalSeconds < DelaiAntiDoublonSec)
                return;

            // Vérifier qu'on a bien une capture récente de Doctolib en RAM (< 14 s)
            byte[]? cap1, cap2;
            lock (_verrouCapture)
            {
                cap1 = (_captureRecente != null && (DateTime.Now - _dateCaptureRecente).TotalSeconds <= AgeMaxCaptureSec)
                    ? _captureRecente
                    : null;
                cap2 = (_capturePrecedente != null && (DateTime.Now - _dateCapturePrecedente).TotalSeconds <= AgeMaxCaptureSec)
                    ? _capturePrecedente
                    : null;
            }

            if (cap1 == null && cap2 == null)
            {
                // Impression venant d'ailleurs (Word, MedCompanion, etc.) → ignorée sans solliciter le GPU
                return;
            }

            _dernierDeclenchement = DateTime.Now;
            var imp = nouvelleImprimante;
            var jobNom = nouveauJobNom ?? "";
            _ = Task.Run(() => TraiterImpressionDoctolibAsync(cap1, cap2, imp, jobNom));
        }

        private static bool EstImprimanteVirtuelle(string nom)
        {
            if (string.IsNullOrWhiteSpace(nom)) return true;
            var lower = nom.ToLowerInvariant();
            return ImprimantesVirtuellesIgnorees.Any(v => lower.Contains(v));
        }

        // ── 3. Lecture Qwen 4 Vision + contrôle identité patient ─────────────

        private async Task TraiterImpressionDoctolibAsync(byte[]? capRecente, byte[]? capPrecedente, string imprimante, string jobNom)
        {
            if (Interlocked.CompareExchange(ref _analyseEnCours, 1, 0) != 0) return;

            try
            {
                Statut?.Invoke($"🖨️ Impression détectée ({imprimante}) — Sam vérifie s'il s'agit d'une ordonnance…");

                SamOrdonnanceAnalyse? resultat = null;
                byte[]? imageRetenue = null;

                if (capRecente != null)
                {
                    var r1 = await AppelerVisionOrdonnanceAsync(capRecente);
                    if (r1 is { EstOrdonnance: true })
                    {
                        resultat = r1;
                        imageRetenue = capRecente;
                    }
                }

                // Filet anti-fenêtre fermée : si la capture t=0 était masquée/fermée par la boîte d'impression,
                // on vérifie la capture t-1,5s (prise juste avant le clic Imprimer) !
                if (resultat == null && capPrecedente != null)
                {
                    var r2 = await AppelerVisionOrdonnanceAsync(capPrecedente);
                    if (r2 is { EstOrdonnance: true })
                    {
                        resultat = r2;
                        imageRetenue = capPrecedente;
                    }
                }

                if (resultat == null || imageRetenue == null)
                {
                    SamStockageService.Journaliser($"🖨️ Impression ({imprimante}) ignorée par Sam : pas une ordonnance.");
                    Statut?.Invoke("🖨️ Impression ignorée par Sam (document non identifié comme ordonnance).");
                    return;
                }

                resultat.ImagePng = imageRetenue;
                resultat.ImprimanteNom = imprimante;
                resultat.JobNom = jobNom;
                RapprocherPatient(resultat);

                var typeLabel = resultat.EstSecurisee ? "ordonnance sécurisée" : "ordonnance";
                SamStockageService.Journaliser($"🔐 Sam a détecté une {typeLabel} ({resultat.Medicaments.Count} médicament(s), concordance={(resultat.CorrespondanceCertaine ? "exacte" : "à vérifier")}).");
                Statut?.Invoke($"🔐 Sam a repéré une {typeLabel} — confirmation demandée.");

                OrdonnanceDetectee?.Invoke(resultat);
            }
            catch (Exception ex)
            {
                SamStockageService.Journaliser($"⚠️ Erreur analyse impression Doctolib : {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _analyseEnCours, 0);
            }
        }

        private static async Task<SamOrdonnanceAnalyse?> AppelerVisionOrdonnanceAsync(byte[] png, CancellationToken ct = default)
        {
            try
            {
                var imageReduite = RedimensionnerSiNecessaire(png, LargeurMaxVision);
                var vision = new LLM.LlamaCppProvider();
                var (ok, brut, err) = await vision.AnalyzeImageAsync(PromptAnalyseOrdonnance, imageReduite, maxTokens: 900, cancellationToken: ct);
                if (!ok || string.IsNullOrWhiteSpace(brut))
                {
                    SamStockageService.Journaliser($"⚠️ Vision ordonnance sans réponse : {err ?? "vide"}");
                    return null;
                }

                return ParserJsonOrdonnance(brut);
            }
            catch (Exception ex)
            {
                SamStockageService.Journaliser($"⚠️ Vision ordonnance exception : {ex.Message}");
                return null;
            }
        }

        private static SamOrdonnanceAnalyse? ParserJsonOrdonnance(string brut)
        {
            try
            {
                var debut = brut.IndexOf('{');
                var fin = brut.LastIndexOf('}');
                if (debut < 0 || fin <= debut) return null;

                using var doc = JsonDocument.Parse(brut[debut..(fin + 1)]);
                var root = doc.RootElement;

                var res = new SamOrdonnanceAnalyse
                {
                    EstOrdonnance = root.TryGetProperty("est_ordonnance", out var eo) && eo.ValueKind == JsonValueKind.True,
                    EstSecurisee = root.TryGetProperty("est_securisee", out var es) && es.ValueKind == JsonValueKind.True,
                    PatientNomLu = LireChaine(root, "patient_nom"),
                    PatientPrenomLu = LireChaine(root, "patient_prenom"),
                    DateNaissanceLue = LireChaine(root, "date_naissance"),
                    DateOrdonnance = LireChaine(root, "date_ordonnance"),
                    ResumeCourt = LireChaine(root, "resume_court")
                };

                if (root.TryGetProperty("medicaments", out var meds) && meds.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in meds.EnumerateArray())
                    {
                        var nom = LireChaine(m, "nom");
                        var pos = LireChaine(m, "posologie");
                        var dur = LireChaine(m, "duree");
                        if (!string.IsNullOrWhiteSpace(nom))
                        {
                            res.Medicaments.Add(new SamMedicamentExtrait
                            {
                                Nom = nom,
                                Posologie = pos,
                                Duree = dur
                            });
                        }
                    }
                }

                // Double vérification déterministe pour les molécules stupéfiantes pédo-psy (méthylphénidate)
                if (!res.EstSecurisee && res.Medicaments.Any(m => EstStupefiantConnu(m.Nom)))
                    res.EstSecurisee = true;

                return res;
            }
            catch
            {
                return null;
            }
        }

        private static bool EstStupefiantConnu(string nom)
        {
            var l = Normaliser(nom);
            return l.Contains("ritaline") || l.Contains("quasym") || l.Contains("medikinet")
                || l.Contains("concerta") || l.Contains("methylphenidate") || l.Contains("xurta");
        }

        private void RapprocherPatient(SamOrdonnanceAnalyse analyse)
        {
            var nomLu = Normaliser(analyse.PatientNomLu);
            var prenomLu = Normaliser(analyse.PatientPrenomLu);
            var dobLue = NormaliserDate(analyse.DateNaissanceLue);
            var tous = _patientIndex.GetAllPatients();
            var actif = _obtenirPatientOuvert();

            if (!string.IsNullOrEmpty(nomLu))
            {
                var candidats = tous.Where(p =>
                {
                    var pNom = Normaliser(p.Nom);
                    var pPrenom = Normaliser(p.Prenom);
                    bool nomOk = pNom == nomLu || pNom.Contains(nomLu) || nomLu.Contains(pNom);
                    if (!nomOk) return false;
                    if (string.IsNullOrEmpty(prenomLu)) return true;
                    return pPrenom == prenomLu || pPrenom.StartsWith(prenomLu) || prenomLu.StartsWith(pPrenom);
                }).ToList();

                if (candidats.Count == 1)
                {
                    var c = candidats[0];
                    bool dobConcorde = string.IsNullOrEmpty(dobLue)
                        || string.IsNullOrEmpty(c.Dob)
                        || NormaliserDate(c.Dob) == dobLue;
                    analyse.PatientPropose = c;
                    analyse.CorrespondanceCertaine = !string.IsNullOrEmpty(prenomLu) && dobConcorde;
                    analyse.RaisonCorrespondance = analyse.CorrespondanceCertaine
                        ? $"Identité concordante ({c.NomComplet})"
                        : $"Nom proche trouvé ({c.NomComplet}) — vérifiez la date de naissance";
                    return;
                }

                if (candidats.Count > 1 && !string.IsNullOrEmpty(dobLue))
                {
                    var exactDob = candidats.FirstOrDefault(c => NormaliserDate(c.Dob) == dobLue);
                    if (exactDob != null)
                    {
                        analyse.PatientPropose = exactDob;
                        analyse.CorrespondanceCertaine = true;
                        analyse.RaisonCorrespondance = $"Identité + date de naissance concordantes ({exactDob.NomComplet})";
                        return;
                    }
                }
            }

            // Repli : dossier ouvert à l'écran, TOUJOURS marqué « à vérifier » si l'identité lue ne concorde pas
            analyse.PatientPropose = actif;
            analyse.CorrespondanceCertaine = false;
            analyse.RaisonCorrespondance = actif != null
                ? $"Identité non confirmée automatiquement (lu : « {analyse.PatientPrenomLu} {analyse.PatientNomLu} ») — vérifiez le dossier avant de classer"
                : "Aucun dossier correspondant trouvé automatiquement — sélectionnez le patient";
        }

        private static string LireChaine(JsonElement el, string prop)
            => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
                ? (v.GetString()?.Trim() ?? "")
                : "";

        private static string Normaliser(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var norm = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (var c in norm)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
                else if (c is ' ' or '-' or '\'') sb.Append(' ');
            }
            return string.Join(" ", sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        private static string NormaliserDate(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var chiffres = new string(s.Where(char.IsDigit).ToArray());
            return chiffres.Length == 8 ? chiffres : "";
        }

        private static byte[] RedimensionnerSiNecessaire(byte[] png, int largeurMax)
        {
            try
            {
                using var msIn = new MemoryStream(png);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = msIn;
                bmp.EndInit();
                bmp.Freeze();

                if (bmp.PixelWidth <= largeurMax) return png;

                double f = (double)largeurMax / bmp.PixelWidth;
                var scaled = new TransformedBitmap(bmp, new System.Windows.Media.ScaleTransform(f, f));
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(scaled));
                using var msOut = new MemoryStream();
                enc.Save(msOut);
                return msOut.ToArray();
            }
            catch
            {
                return png;
            }
        }

        // ── Win32 (fenêtre Doctolib externe éventuelle) ──────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    }
}
