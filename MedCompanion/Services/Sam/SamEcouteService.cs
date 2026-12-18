using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MedCompanion.Models;
using MedCompanion.Services.Consultation;
using MedCompanion.Services.Journee;
using MedCompanion.Services.Voice;
using NAudio.Wave;

namespace MedCompanion.Services.Sam
{
    /// <summary>
    /// Moteur d'écoute silencieuse de Sam (PLAN_SAM_INTERNE.md) :
    ///  - Démarre automatiquement à l'ouverture d'un dossier patient en mode Consultation.
    ///  - Mémoire incrémentale anti-débordement : chaque tronçon (~30 s de parole) est digéré en notes
    ///    par Gemma 4 (V100), puis le tampon du tronçon repart à zéro.
    ///  - Détection intelligente de fin de séance : formule de clôture (« au revoir », « prochain RDV »)
    ///    confirmée par Gemma 4 + silence (45 s si fin de créneau agenda atteinte, 90 s sinon),
    ///    plus bouton facultatif « Fin de séance » et filet 15 min de silence.
    ///  - Priorité absolue à la dictée manuelle (Whisper.IsActive). Zéro audio sauvegardé sur disque.
    /// </summary>
    public sealed class SamEcouteService : IDisposable
    {
        private const int Taux = 16000;
        private const int DureeSegmentSec = 10;                 // segment Whisper toutes les 10 s
        private const int ParoleMinMs = 450;                    // filtre anti-silence Silero VAD
        private const int SeuilMotsTroncon = 15;                // minimum de mots dans le nouveau tronçon
        private static readonly TimeSpan IntervalleTroncon = TimeSpan.FromSeconds(30);
        private const int MaxPointsNotes = 18;                  // plafond propre des puces incrémentales
        private const int SeuilMotsSeanceValide = 60;
        private const int SeuilParoleSecSeanceValide = 45;

        private readonly WhisperStreamingService _whisper;
        private readonly SamStockageService _stockage;
        private readonly SamAnalyseService _analyse;
        private readonly object _verrouAudio = new();
        private readonly object _verrouSession = new();

        private WaveInEvent? _micro;
        private readonly List<float> _tamponAudio = new();
        private string _microNom = "";
        private int _microIndex;

        // État de la séance active (strictement liée au dossier ouvert)
        private string _patientDossier = "";
        private string _patientNom = "";
        private string _patientAge = "";
        private DateTime _debutSeance;
        private DateTime? _rdvDebut;
        private DateTime? _rdvFin;
        private string _horaireRdvTexte = "";
        private bool _noteEnregistreePourSeance;
        private bool _modeConsultationVisible;
        private bool _coupeSeance;
        private bool _estExcluPatient;
        private SamEtat _etat = SamEtat.Inactif;

        // Deux tampons distincts :
        //  - _transcriptionAffichage : flux Whisper complet pour l'observation + brouillon du soir
        //  - _tronconCourant         : UNIQUEMENT le nouveau tronçon envoyé à Gemma 4, remis à zéro après digestion
        private readonly StringBuilder _transcriptionAffichage = new();
        private readonly StringBuilder _tronconCourant = new();
        private readonly List<string> _pointsCles = new();
        private readonly List<SamAnticipation> _anticipations = new();
        private readonly HashSet<SamTypeAnticipation> _anticipationsEcartees = new();

        private string _dernierStatutAnalyse = "En attente de parole…";
        private bool _clotureDetectee;
        private DateTime _heureClotureDetectee = DateTime.MinValue;
        private string _detailCloture = "";
        private bool _generationSuiviEnCours;
        private SamBrouillon? _propositionSuivi;
        private bool _brouillonDejaGenerePourSeance;

        // Télémétrie acoustique (comparatif Amazon USB vs Jabra Speak2 40)
        private int _nbSegmentsTranscrits;
        private int _nbTronconsDigerees;
        private int _nbMots;
        private int _motsTronconCourant;
        private int _dureeParoleMs;
        private double _sommeDbSegments;
        private int _nbSegmentsDb;
        private DateTime _derniereParole = DateTime.Now;
        private DateTime _derniereAnalyse = DateTime.MinValue;
        private int _traitementSegmentEnCours;
        private int _analyseEnCours;
        private bool _dispose;

        private System.Threading.Timer? _timerSurveillance;

        public event Action<SamInstantanee>? EtatChange;

        public SamEcouteService(
            WhisperStreamingService whisper,
            SamStockageService stockage,
            SamAnalyseService analyse)
        {
            _whisper = whisper;
            _stockage = stockage;
            _analyse = analyse;

            _timerSurveillance = new System.Threading.Timer(_ => SurveillerEtat(), null, 2000, 2000);
        }

        public SamInstantanee ObtenirInstantanee()
        {
            lock (_verrouSession)
            {
                return new SamInstantanee
                {
                    Etat = _etat,
                    PatientDossier = _patientDossier,
                    MicroNom = _microNom,
                    HoraireRdvTexte = _horaireRdvTexte,
                    NbSegments = _nbSegmentsTranscrits,
                    NbTronconsDigerees = _nbTronconsDigerees,
                    NbMots = _nbMots,
                    DureeParoleSecondes = _dureeParoleMs / 1000,
                    NiveauMoyenDb = _nbSegmentsDb > 0 ? Math.Round(_sommeDbSegments / _nbSegmentsDb, 1) : 0,
                    TranscriptionEnDirect = _transcriptionAffichage.ToString(),
                    DernierStatutAnalyse = _dernierStatutAnalyse,
                    ClotureDetectee = _clotureDetectee,
                    DetailCloture = _detailCloture,
                    PointsCles = _pointsCles.ToList(),
                    Anticipations = _anticipations.Where(a => !a.Ecartee).Take(3).ToList(),
                    EstExcluPatient = _estExcluPatient,
                    GenerationSuiviEnCours = _generationSuiviEnCours,
                    PropositionSuivi = _propositionSuivi
                };
            }
        }

        public void DefinirModeConsultationVisible(bool visible)
        {
            bool aChange;
            lock (_verrouSession)
            {
                aChange = _modeConsultationVisible != visible;
                _modeConsultationVisible = visible;
            }
            if (!aChange) return;

            if (!visible)
            {
                ArreterMicro();
                MettreAJourEtat(SamEtat.Inactif);
            }
            else
            {
                DemarrerSiAutorise();
            }
        }

        public void OuvrirPatient(PatientIndexEntry? patient)
        {
            var nouveauDossier = patient != null ? Path.GetFileName(patient.DirectoryPath.TrimEnd('\\', '/')) : "";

            lock (_verrouSession)
            {
                if (string.Equals(_patientDossier, nouveauDossier, StringComparison.OrdinalIgnoreCase) && patient != null)
                    return;
            }

            CloreSeanceCourante();

            // Chercher l'éventuel créneau du jour dans l'agenda (indice de début/fin de séance)
            DateTime? rdvDebut = null, rdvFin = null;
            string horaireRdv = "";
            if (!string.IsNullOrWhiteSpace(nouveauDossier))
            {
                try
                {
                    var fil = JourneeService.Instance.Calculer(DateTime.Today, avecHorsAgenda: false);
                    var rdv = fil.RendezVous
                        .Where(r => string.Equals(r.Dossier, nouveauDossier, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(r => Math.Abs((r.Rdv.Debut - DateTime.Now).TotalMinutes))
                        .FirstOrDefault();
                    if (rdv != null)
                    {
                        rdvDebut = rdv.Rdv.Debut;
                        rdvFin = rdv.Rdv.Fin;
                        horaireRdv = $"RDV {rdv.Rdv.Debut:HH'h'mm}–{rdv.Rdv.Fin:HH'h'mm}";
                    }
                }
                catch { }
            }

            lock (_verrouSession)
            {
                _patientDossier = nouveauDossier;
                _patientNom = patient?.NomComplet ?? "";
                _patientAge = patient?.Age.HasValue == true ? $"{patient.Age} ans" : "";
                _debutSeance = DateTime.Now;
                _rdvDebut = rdvDebut;
                _rdvFin = rdvFin;
                _horaireRdvTexte = horaireRdv;
                _noteEnregistreePourSeance = false;
                _coupeSeance = false;
                _estExcluPatient = !string.IsNullOrWhiteSpace(nouveauDossier) && _stockage.EstExclu(nouveauDossier);

                _transcriptionAffichage.Clear();
                _tronconCourant.Clear();
                _pointsCles.Clear();
                _anticipations.Clear();
                _anticipationsEcartees.Clear();
                _nbSegmentsTranscrits = 0;
                _nbTronconsDigerees = 0;
                _nbMots = 0;
                _motsTronconCourant = 0;
                _dureeParoleMs = 0;
                _sommeDbSegments = 0;
                _nbSegmentsDb = 0;
                _derniereParole = DateTime.Now;
                _derniereAnalyse = DateTime.MinValue;
                _dernierStatutAnalyse = "En attente de parole…";
                _clotureDetectee = false;
                _heureClotureDetectee = DateTime.MinValue;
                _detailCloture = "";
                _generationSuiviEnCours = false;
                _propositionSuivi = null;
                _brouillonDejaGenerePourSeance = false;
            }

            DemarrerSiAutorise();
        }

        public void SignalerNoteEnregistree()
        {
            lock (_verrouSession)
            {
                _noteEnregistreePourSeance = true;
            }
        }

        public void BasculerCoupeSeance()
        {
            bool coupe;
            lock (_verrouSession)
            {
                if (_etat is SamEtat.FinSeance or SamEtat.PauseSilence)
                {
                    _coupeSeance = false;
                    _clotureDetectee = false;
                    _detailCloture = "";
                    _derniereParole = DateTime.Now;
                    coupe = false;
                }
                else
                {
                    _coupeSeance = !_coupeSeance;
                    coupe = _coupeSeance;
                }
            }
            if (coupe)
            {
                ArreterMicro();
                MettreAJourEtat(SamEtat.CoupeSeance);
            }
            else
            {
                _derniereParole = DateTime.Now;
                DemarrerSiAutorise();
            }
        }

        /// <summary>Bouton optionnel « Fin de séance » : digère le dernier tronçon, coupe le micro et génère la proposition de note de suivi via Qwen 4.</summary>
        public async Task TerminerSeanceManuellementAsync()
        {
            ArreterMicro();
            bool aDuReste;
            lock (_verrouSession)
            {
                aDuReste = _tronconCourant.Length > 0;
                _clotureDetectee = true;
                _detailCloture = "Clôturée manuellement";
            }
            if (aDuReste)
                await DigererTronconCourantAsync(forcer: true);

            MettreAJourEtat(SamEtat.FinSeance);
            await FinaliserSeanceAvecQwenAsync(seuilReduit: true);
        }

        public void MarquerPropositionTraitee(string? brouillonId)
        {
            bool change = false;
            lock (_verrouSession)
            {
                if (_propositionSuivi != null && (string.IsNullOrEmpty(brouillonId) || _propositionSuivi.Id == brouillonId))
                {
                    _propositionSuivi = null;
                    change = true;
                }
            }
            if (change) NotifierUI();
        }

        /// <summary>
        /// Passe la consultation brute dans Qwen 4 (format Consultation de suivi) pour produire
        /// immédiatement la proposition « à confirmer » dans le panneau de consultation.
        /// </summary>
        private async Task FinaliserSeanceAvecQwenAsync(bool seuilReduit)
        {
            if (_dispose) return;

            string dossier, nom, age, micro, transcription;
            DateTime debut;
            List<string> points, anticipations;
            int secParole, nbMots;
            double dbMoy;

            lock (_verrouSession)
            {
                if (_generationSuiviEnCours || _brouillonDejaGenerePourSeance || _noteEnregistreePourSeance)
                    return;
                if (string.IsNullOrWhiteSpace(_patientDossier))
                    return;

                secParole = _dureeParoleMs / 1000;
                nbMots = _nbMots;
                var aAssezDeMatiere = seuilReduit
                    ? (nbMots >= 15 || _pointsCles.Count > 0)
                    : (nbMots >= SeuilMotsSeanceValide || secParole >= SeuilParoleSecSeanceValide || _pointsCles.Count >= 2);
                if (!aAssezDeMatiere)
                    return;

                _generationSuiviEnCours = true;
                _dernierStatutAnalyse = "Rédaction de la note de suivi par Qwen 4…";

                dossier = _patientDossier;
                nom = _patientNom;
                age = _patientAge;
                debut = _debutSeance;
                micro = _microNom;
                transcription = _transcriptionAffichage.ToString().Trim();
                points = _pointsCles.ToList();
                anticipations = _anticipations.Where(a => !a.Ecartee).Select(a => $"{a.Titre} : {a.Detail}").ToList();
                dbMoy = _nbSegmentsDb > 0 ? Math.Round(_sommeDbSegments / _nbSegmentsDb, 1) : 0;
            }

            NotifierUI();

            try
            {
                var (ok, res, err) = await _analyse.GenererNoteSuiviFinSeanceAsync(
                    nom, age, debut, points, transcription);

                if (!ok || res == null)
                {
                    SamStockageService.Journaliser($"⚠️ Proposition suivi Qwen 4 échouée : {err}");
                    lock (_verrouSession)
                    {
                        if (string.Equals(_patientDossier, dossier, StringComparison.OrdinalIgnoreCase))
                        {
                            _generationSuiviEnCours = false;
                            _dernierStatutAnalyse = $"Erreur Qwen 4 ({err ?? "indisponible"})";
                        }
                    }
                    NotifierUI();
                    return;
                }

                var brouillon = new SamBrouillon
                {
                    PatientDossier = dossier,
                    PatientNom = nom,
                    DateSeance = debut,
                    GenereLe = DateTime.Now,
                    ResumeStructure = res.MarkdownNote,
                    PointsCles = points,
                    PucesSuivi = res.Puces,
                    VerbatimSuivi = res.Verbatim,
                    EstFormatSuivi = true,
                    Anticipations = anticipations,
                    MicroUtilise = micro,
                    DureeParoleSecondes = secParole,
                    NbMots = nbMots,
                    NiveauMoyenDb = dbMoy
                };

                _stockage.EnregistrerBrouillon(brouillon);
                SamStockageService.Journaliser($"✅ Proposition note de suivi générée ({res.ServeurUtilise}, {res.Puces.Count} puce(s), {res.Verbatim.Count} verbatim).");

                lock (_verrouSession)
                {
                    if (string.Equals(_patientDossier, dossier, StringComparison.OrdinalIgnoreCase))
                    {
                        _generationSuiviEnCours = false;
                        _brouillonDejaGenerePourSeance = true;
                        _propositionSuivi = brouillon;
                        _dernierStatutAnalyse = $"Note de suivi prête à confirmer ({res.ServeurUtilise})";
                    }
                }
                NotifierUI();
            }
            catch (Exception ex)
            {
                SamStockageService.Journaliser($"⚠️ Exception proposition suivi Qwen 4 : {ex.Message}");
                lock (_verrouSession)
                {
                    _generationSuiviEnCours = false;
                }
                NotifierUI();
            }
        }

        private async Task GenererBrouillonEnArrierePlanAsync(SamSeanceEnAttente seance)
        {
            try
            {
                var (ok, res, err) = await _analyse.GenererNoteSuiviFinSeanceAsync(
                    seance.PatientNom, seance.AgeTexte, seance.DateSeance,
                    seance.PointsTempsReel, seance.TranscriptionBrute);

                if (!ok || res == null)
                {
                    SamStockageService.Journaliser($"⚠️ Brouillon différé (sera repris le soir) : {err}");
                    return;
                }

                var brouillon = new SamBrouillon
                {
                    PatientDossier = seance.PatientDossier,
                    PatientNom = seance.PatientNom,
                    DateSeance = seance.DateSeance,
                    GenereLe = DateTime.Now,
                    ResumeStructure = res.MarkdownNote,
                    PointsCles = seance.PointsTempsReel,
                    PucesSuivi = res.Puces,
                    VerbatimSuivi = res.Verbatim,
                    EstFormatSuivi = true,
                    Anticipations = seance.Anticipations,
                    MicroUtilise = seance.MicroUtilise,
                    DureeParoleSecondes = seance.DureeParoleSecondes,
                    NbMots = seance.NbMots,
                    NiveauMoyenDb = seance.NiveauMoyenDb
                };

                _stockage.EnregistrerBrouillon(brouillon);
                // Purge immédiate de la transcription brute sur disque dès le brouillon prêt !
                SamStockageService.SupprimerSeanceEnAttente(seance.CheminFichier);
                SamStockageService.Journaliser($"✅ Note de suivi « à confirmer » prête en arrière-plan ({res.ServeurUtilise}) ; verbatim brut purgé.");
            }
            catch (Exception ex)
            {
                SamStockageService.Journaliser($"⚠️ Brouillon arrière-plan : {ex.Message}");
            }
        }

        public void DefinirExclusionPatient(bool exclu)
        {
            string dossier;
            lock (_verrouSession)
            {
                dossier = _patientDossier;
                _estExcluPatient = exclu;
            }
            if (!string.IsNullOrWhiteSpace(dossier))
                _stockage.DefinirExclusion(dossier, exclu);

            if (exclu)
            {
                ArreterMicro();
                MettreAJourEtat(SamEtat.CoupePatient);
            }
            else
            {
                _derniereParole = DateTime.Now;
                DemarrerSiAutorise();
            }
        }

        public void EcarterAnticipation(string id)
        {
            lock (_verrouSession)
            {
                var a = _anticipations.FirstOrDefault(x => x.Id == id);
                if (a != null)
                {
                    a.Ecartee = true;
                    _anticipationsEcartees.Add(a.Type);
                }
            }
            NotifierUI();
        }

        public string ConstruireBlocCompletion()
        {
            lock (_verrouSession)
            {
                if (_pointsCles.Count > 0)
                    return string.Join(Environment.NewLine, _pointsCles.Select(p => $"• {p}"));
                return _transcriptionAffichage.ToString().Trim();
            }
        }

        public void CloreSeanceCourante()
        {
            ArreterMicro();

            SamSeanceEnAttente? aSauver = null;
            string? logResume = null;

            lock (_verrouSession)
            {
                if (!string.IsNullOrWhiteSpace(_patientDossier) && _nbSegmentsTranscrits > 0)
                {
                    var dbMoy = _nbSegmentsDb > 0 ? Math.Round(_sommeDbSegments / _nbSegmentsDb, 1) : 0;
                    var secParole = _dureeParoleMs / 1000;
                    logResume = $"🎙️ Fin séance · micro=\"{_microNom}\" · niveau={dbMoy:0.0} dBFS · " +
                                $"segments={_nbSegmentsTranscrits} · tronçons={_nbTronconsDigerees} · parole={secParole}s · mots={_nbMots} · " +
                                $"note_écrite={(_noteEnregistreePourSeance ? "oui" : "non")}";

                    if (!_noteEnregistreePourSeance
                        && !_brouillonDejaGenerePourSeance
                        && !_generationSuiviEnCours
                        && (_nbMots >= SeuilMotsSeanceValide || secParole >= SeuilParoleSecSeanceValide || _pointsCles.Count >= 2))
                    {
                        aSauver = new SamSeanceEnAttente
                        {
                            PatientDossier = _patientDossier,
                            PatientNom = _patientNom,
                            AgeTexte = _patientAge,
                            DateSeance = _debutSeance,
                            TranscriptionBrute = _transcriptionAffichage.ToString().Trim(),
                            PointsTempsReel = _pointsCles.ToList(),
                            Anticipations = _anticipations.Where(a => !a.Ecartee).Select(a => $"{a.Titre} : {a.Detail}").ToList(),
                            MicroUtilise = _microNom,
                            DureeParoleSecondes = secParole,
                            NbMots = _nbMots,
                            NiveauMoyenDb = dbMoy
                        };
                    }
                }
            }

            if (logResume != null) SamStockageService.Journaliser(logResume);
            if (aSauver != null)
            {
                _stockage.EnregistrerSeanceEnAttente(aSauver);
                SamStockageService.Journaliser($"📝 Séance sans note : lancement génération note de suivi Qwen 4 ({aSauver.NbMots} mots).");
                var seanceCapture = aSauver;
                _ = Task.Run(() => GenererBrouillonEnArrierePlanAsync(seanceCapture));
            }
        }

        // ── Micro & capture RAM ──────────────────────────────────────────────

        private void DemarrerSiAutorise()
        {
            if (_dispose) return;
            var s = AppSettings.Load();
            if (!s.SamActif)
            {
                ArreterMicro();
                MettreAJourEtat(SamEtat.Inactif);
                return;
            }

            bool visible, coupe, exclu;
            string dossier;
            lock (_verrouSession)
            {
                visible = _modeConsultationVisible;
                coupe = _coupeSeance;
                exclu = _estExcluPatient;
                dossier = _patientDossier;
            }

            if (!visible || string.IsNullOrWhiteSpace(dossier))
            {
                ArreterMicro();
                MettreAJourEtat(SamEtat.Inactif);
                return;
            }
            if (exclu) { ArreterMicro(); MettreAJourEtat(SamEtat.CoupePatient); return; }
            if (coupe) { ArreterMicro(); MettreAJourEtat(SamEtat.CoupeSeance); return; }

            _ = DetecteurTour.Disponible;

            if (_micro != null)
            {
                MettreAJourEtat(_whisper.IsActive ? SamEtat.PauseDictee : SamEtat.Ecoute);
                return;
            }

            var (idx, nom) = WhisperStreamingService.ResoudreMicro(s.MicrophoneDeviceName);
            _microIndex = idx ?? 0;
            _microNom = nom ?? "Micro par défaut";

            var w = new WaveInEvent
            {
                DeviceNumber = _microIndex,
                WaveFormat = new WaveFormat(Taux, 16, 1),
                BufferMilliseconds = 100,
                NumberOfBuffers = 4
            };
            w.DataAvailable += SurAudio;
            try
            {
                lock (_verrouAudio) _tamponAudio.Clear();
                w.StartRecording();
                _micro = w;
                MettreAJourEtat(_whisper.IsActive ? SamEtat.PauseDictee : SamEtat.Ecoute);
            }
            catch (Exception ex)
            {
                w.Dispose();
                System.Diagnostics.Debug.WriteLine($"[SamEcoute] Micro indisponible : {ex.Message}");
                MettreAJourEtat(SamEtat.Inactif);
            }
        }

        private void ArreterMicro()
        {
            var w = _micro;
            _micro = null;
            if (w != null)
            {
                w.DataAvailable -= SurAudio;
                try { w.StopRecording(); } catch { }
                w.Dispose();
            }
            lock (_verrouAudio) _tamponAudio.Clear();
        }

        private void SurAudio(object? sender, WaveInEventArgs e)
        {
            if (_dispose) return;

            if (_whisper.IsActive)
            {
                lock (_verrouAudio) _tamponAudio.Clear();
                if (_etat != SamEtat.PauseDictee) MettreAJourEtat(SamEtat.PauseDictee);
                return;
            }

            if (_etat == SamEtat.PauseDictee)
                MettreAJourEtat(SamEtat.Ecoute);

            var n = e.BytesRecorded / 2;
            var samples = new float[n];
            for (int i = 0; i < n; i++)
                samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;

            float[]? aTraiter = null;
            lock (_verrouAudio)
            {
                _tamponAudio.AddRange(samples);
                if (_tamponAudio.Count >= Taux * DureeSegmentSec)
                {
                    aTraiter = _tamponAudio.ToArray();
                    _tamponAudio.Clear();
                }
            }

            if (aTraiter != null)
                _ = Task.Run(() => TraiterSegmentAsync(aTraiter));
        }

        private async Task TraiterSegmentAsync(float[] audio)
        {
            if (_dispose || _whisper.IsActive) return;
            if (Interlocked.CompareExchange(ref _traitementSegmentEnCours, 1, 0) != 0) return;

            try
            {
                double sommeCarres = 0;
                float pic = 0;
                for (int i = 0; i < audio.Length; i++)
                {
                    var v = audio[i];
                    sommeCarres += v * v;
                    var a = Math.Abs(v);
                    if (a > pic) pic = a;
                }
                var rms = Math.Sqrt(sommeCarres / Math.Max(1, audio.Length)) + 1e-12;
                var db = 20.0 * Math.Log10(rms);

                var msParole = DetecteurTour.MsDeParole(audio);
                if (msParole >= 0)
                {
                    if (msParole < ParoleMinMs) return;
                }
                else
                {
                    if (db < -48.0) return;
                    msParole = DureeSegmentSec * 500;
                }

                var audioNorm = NormaliserDoucement(audio, pic);
                if (_whisper.IsActive) return;

                var texte = await _whisper.RelireAsync(audioNorm);
                if (string.IsNullOrWhiteSpace(texte)) return;

                texte = NettoyerHallucinationsCourantes(texte);
                if (string.IsNullOrWhiteSpace(texte)) return;

                var mots = texte.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                bool declencherTroncon = false;

                lock (_verrouSession)
                {
                    if (string.IsNullOrWhiteSpace(_patientDossier)) return;

                    if (_transcriptionAffichage.Length > 0) _transcriptionAffichage.Append('\n');
                    _transcriptionAffichage.Append($"[{DateTime.Now:HH:mm}] {texte}");

                    if (_tronconCourant.Length > 0) _tronconCourant.Append(' ');
                    _tronconCourant.Append(texte);

                    _nbSegmentsTranscrits++;
                    _nbMots += mots;
                    _motsTronconCourant += mots;
                    _dureeParoleMs += msParole;
                    _sommeDbSegments += db;
                    _nbSegmentsDb++;
                    _derniereParole = DateTime.Now;

                    // Si de nouvelles paroles arrivent après une détection d'au revoir, la consultation continue !
                    if (_clotureDetectee)
                    {
                        _clotureDetectee = false;
                        _detailCloture = "";
                    }

                    if (_motsTronconCourant >= SeuilMotsTroncon
                        && DateTime.Now - _derniereAnalyse >= IntervalleTroncon)
                    {
                        declencherTroncon = true;
                    }
                }

                NotifierUI();

                if (declencherTroncon)
                    _ = DigererTronconCourantAsync(forcer: false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SamEcoute] Segment : {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _traitementSegmentEnCours, 0);
            }
        }

        /// <summary>
        /// Envoie UNIQUEMENT le nouveau tronçon + les notes existantes à Gemma 4 (V100),
        /// intègre les nouveaux points, puis REMET À ZÉRO le tampon du tronçon.
        /// </summary>
        private async Task DigererTronconCourantAsync(bool forcer)
        {
            if (_dispose) return;
            if (Interlocked.CompareExchange(ref _analyseEnCours, 1, 0) != 0) return;

            try
            {
                string troncon, prenom, ageTexte, dossierCapture, horaireRdv;
                List<string> notesExistantes;

                lock (_verrouSession)
                {
                    if (!forcer && _motsTronconCourant < SeuilMotsTroncon) return;
                    if (_tronconCourant.Length == 0) return;

                    troncon = _tronconCourant.ToString();
                    notesExistantes = _pointsCles.ToList();
                    prenom = _patientNom.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    ageTexte = _patientAge;
                    dossierCapture = _patientDossier;
                    horaireRdv = _horaireRdvTexte;
                    _derniereAnalyse = DateTime.Now;
                    _dernierStatutAnalyse = "Analyse du tronçon en cours (V100)…";
                }

                NotifierUI();

                var (resultat, diagnostic) = await _analyse.AnalyserTronconAsync(
                    notesExistantes, troncon, prenom, ageTexte, horaireRdv);

                lock (_verrouSession)
                {
                    if (!string.Equals(_patientDossier, dossierCapture, StringComparison.OrdinalIgnoreCase))
                        return;

                    _dernierStatutAnalyse = diagnostic;
                    if (resultat == null)
                    {
                        NotifierUI();
                        return;
                    }

                    // ✅ Tronçon digéré → remise à zéro de la mémoire de travail (anti-débordement !)
                    // On ne retire que la portion envoyée au cas où de nouveaux mots seraient arrivés pendant l'appel.
                    if (_tronconCourant.Length >= troncon.Length)
                        _tronconCourant.Remove(0, troncon.Length);
                    else
                        _tronconCourant.Clear();
                    _motsTronconCourant = _tronconCourant.ToString()
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                    _nbTronconsDigerees++;

                    foreach (var pt in resultat.NouveauxPoints)
                    {
                        if (!_pointsCles.Any(x => string.Equals(x, pt, StringComparison.OrdinalIgnoreCase)))
                            _pointsCles.Add(pt);
                    }
                    while (_pointsCles.Count > MaxPointsNotes)
                        _pointsCles.RemoveAt(0);

                    foreach (var ant in resultat.Anticipations)
                    {
                        if (_anticipationsEcartees.Contains(ant.Type)) continue;
                        var existante = _anticipations.FirstOrDefault(x => x.Type == ant.Type);
                        if (existante == null)
                            _anticipations.Add(ant);
                        else
                        {
                            existante.Detail = ant.Detail;
                            if (!string.IsNullOrWhiteSpace(ant.TextePreRempli))
                                existante.TextePreRempli = ant.TextePreRempli;
                        }
                    }

                    if (resultat.FinDeSeance)
                    {
                        _clotureDetectee = true;
                        _heureClotureDetectee = DateTime.Now;
                        _detailCloture = string.IsNullOrWhiteSpace(resultat.DetailFinSeance)
                            ? "Fin d'échange détectée"
                            : resultat.DetailFinSeance;
                        _dernierStatutAnalyse = $"{diagnostic} · clôture repérée (attente silence)";
                    }
                }

                NotifierUI();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SamEcoute] Tronçon : {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _analyseEnCours, 0);
            }
        }

        private void SurveillerEtat()
        {
            if (_dispose) return;

            if (_micro != null && _whisper.IsActive && _etat != SamEtat.PauseDictee)
            {
                MettreAJourEtat(SamEtat.PauseDictee);
                return;
            }

            if (_micro != null && !_whisper.IsActive && _etat == SamEtat.PauseDictee)
            {
                MettreAJourEtat(SamEtat.Ecoute);
                return;
            }

            if (_micro == null || _etat != SamEtat.Ecoute) return;

            // 1. Clôture intelligente : formule d'au revoir + silence (45 s proche/après fin agenda, 90 s sinon)
            bool cloturerAuto = false;
            lock (_verrouSession)
            {
                if (_clotureDetectee)
                {
                    bool procheOuApresFinAgenda = !_rdvFin.HasValue || DateTime.Now >= _rdvFin.Value.AddMinutes(-5);
                    var delaiSilenceSec = procheOuApresFinAgenda ? 45 : 90;
                    var silenceSec = (DateTime.Now - _derniereParole).TotalSeconds;
                    var depuisClotureSec = (DateTime.Now - _heureClotureDetectee).TotalSeconds;
                    if (silenceSec >= delaiSilenceSec && depuisClotureSec >= delaiSilenceSec)
                        cloturerAuto = true;
                }
            }

            if (cloturerAuto)
            {
                ArreterMicro();
                SamStockageService.Journaliser($"✅ Fin de séance détectée automatiquement ({_detailCloture}).");
                MettreAJourEtat(SamEtat.FinSeance);
                _ = FinaliserSeanceAvecQwenAsync(seuilReduit: false);
                return;
            }

            // 2. Filet de sécurité : silence prolongé (15 min par défaut)
            var seuilMin = Math.Clamp(AppSettings.Load().SamPauseSilenceMinutes, 5, 120);
            if (DateTime.Now - _derniereParole >= TimeSpan.FromMinutes(seuilMin))
            {
                ArreterMicro();
                MettreAJourEtat(SamEtat.PauseSilence);
            }
        }

        private static float[] NormaliserDoucement(float[] audio, float pic)
        {
            if (pic <= 1e-4f || pic >= 0.30f) return audio;
            var gain = Math.Clamp(0.35f / pic, 1f, 8f);
            var res = new float[audio.Length];
            for (int i = 0; i < audio.Length; i++)
                res[i] = Math.Clamp(audio[i] * gain, -0.98f, 0.98f);
            return res;
        }

        private static string NettoyerHallucinationsCourantes(string texte)
        {
            var t = texte.Trim();
            if (t.Length < 4) return "";
            var lower = t.ToLowerInvariant().Trim('.', '!', '?', ' ', '…');
            if (lower is "merci" or "sous-titrage" or "sous-titres" or "merci d'avoir regardé"
                or "abonnez-vous" or "sous-titrage société radio-canada" or "sous-titrage st' 501")
                return "";
            return t;
        }

        private void MettreAJourEtat(SamEtat nouvelEtat)
        {
            bool change;
            lock (_verrouSession)
            {
                change = _etat != nouvelEtat;
                _etat = nouvelEtat;
            }
            if (change) NotifierUI();
        }

        private void NotifierUI()
        {
            try { EtatChange?.Invoke(ObtenirInstantanee()); } catch { }
        }

        public void Dispose()
        {
            if (_dispose) return;
            _dispose = true;
            _timerSurveillance?.Dispose();
            _timerSurveillance = null;
            CloreSeanceCourante();
        }
    }
}
