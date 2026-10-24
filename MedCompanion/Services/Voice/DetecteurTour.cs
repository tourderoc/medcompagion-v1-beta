using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MedCompanion.Services.Voice
{
    /// <summary>
    /// Sait quand le médecin a fini de parler à Élise, en moins d'une seconde (24/10/2026).
    ///
    /// Avant : la fin de phrase se déduisait du texte — 4 s sans nouveau mot, après les 2,5 s de
    /// silence que Whisper attend lui-même pour rendre un morceau. Une conversation naturelle se joue
    /// sous la seconde. Deux petits modèles libres, sur le processeur, à côté de Whisper :
    ///  - Silero VAD (MIT) : la voix, distinguée du bruit, toutes les 32 ms ;
    ///  - Smart Turn v3.2 (BSD-2, 94 % en français au banc d'essai de l'éditeur) : à chaque pause,
    ///    écoute les 8 dernières secondes et dit si la phrase est finie ou si l'on cherche ses mots.
    /// Pause courte + phrase finie → fin du tour. Phrase inachevée → on attend, jusqu'à
    /// <see cref="SilenceMaxMs"/> de silence.
    ///
    /// Les fichiers vivent avec les modèles Whisper (réglage WhisperModelsDir), sous « tour ».
    /// Absents, <see cref="Disponible"/> est faux et l'appelant garde l'ancienne détection.
    /// </summary>
    public sealed class DetecteurTour
    {
        private const int Taux = 16000;
        private const int Fenetre = 512;          // 32 ms, la taille imposée par Silero à 16 kHz
        private const int Contexte = 64;          // Silero v5 lit les 64 échantillons précédents
        private const int EchantillonsTour = 8 * Taux;

        /// <summary>Probabilité de voix au-dessus de laquelle une fenêtre est de la parole.</summary>
        public float SeuilVoix { get; set; } = 0.5f;
        /// <summary>Silence après la parole avant de demander à Smart Turn (Pipecat : 200 ms).</summary>
        public int PauseMs { get; set; } = 250;
        /// <summary>Silence qui clôt le tour quoi qu'en dise Smart Turn.</summary>
        public int SilenceMaxMs { get; set; } = 2000;
        /// <summary>Parole minimale pour qu'un tour compte (un raclement de gorge n'en est pas un).</summary>
        public int ParoleMinMs { get; set; } = 250;

        /// <summary>Le médecin a fini sa phrase. Levé une fois par tour, hors du thread audio.</summary>
        public event Action? FinDeTour;

        private static readonly object VerrouModeles = new();
        private static InferenceSession? _vad, _tour;
        private static bool _chargementTente;

        private readonly float[] _etat = new float[2 * 1 * 128];
        private readonly float[] _contexte = new float[Contexte];
        private readonly List<float> _reste = new();
        private readonly List<float> _audioTour = new();   // depuis le début de la parole, 8 s au plus

        private int _paroleMs, _silenceMs, _ecouleMs;

        /// <summary>Aucune parole depuis l'ouverture pendant ce temps : on referme (réveil par erreur,
        /// ou le médecin a renoncé). Le tour se clôt sans rien envoyer.</summary>
        public int AttenteMaxMs { get; set; } = 6000;
        private bool _parle, _evaluation, _demandeFaite, _termine;

        public static string Dossier
        {
            get
            {
                var configure = AppSettings.Load().WhisperModelsDir;
                var racine = string.IsNullOrWhiteSpace(configure)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MedCompanion", "models")
                    : configure.Trim();
                return Path.Combine(racine, "tour");
            }
        }

        /// <summary>Les modèles sont déjà chargés (sans tenter de les charger).</summary>
        public static bool Charge => _vad != null && _tour != null;

        /// <summary>Les deux modèles sont là et se chargent. Le premier appel les charge (~0,2 s).</summary>
        public static bool Disponible
        {
            get
            {
                lock (VerrouModeles)
                {
                    if (_vad != null && _tour != null) return true;
                    if (_chargementTente) return false;
                    return Charger(Dossier);
                }
            }
        }

        /// <summary>Charge les deux modèles depuis un dossier donné (une seule tentative).</summary>
        public static bool Charger(string dossier)
        {
            {
                lock (VerrouModeles)
                {
                    if (_vad != null && _tour != null) return true;
                    _chargementTente = true;
                    try
                    {
                        var vad = Path.Combine(dossier, "silero_vad.onnx");
                        var tour = Path.Combine(dossier, "smart-turn-v3.2-cpu.onnx");
                        if (!File.Exists(vad) || !File.Exists(tour)) return false;
                        var opt = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
                        _vad = new InferenceSession(vad, opt);
                        var optTour = new SessionOptions { IntraOpNumThreads = 4, InterOpNumThreads = 1 };
                        _tour = new InferenceSession(tour, optTour);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[DetecteurTour] Modèles : {ex.Message}");
                        _vad = null; _tour = null;
                        return false;
                    }
                }
            }
        }

        /// <summary>Nouveau tour : à appeler à chaque ouverture du micro.</summary>
        public void Reinitialiser()
        {
            lock (_reste)
            {
                Array.Clear(_etat); Array.Clear(_contexte);
                _reste.Clear(); _audioTour.Clear();
                _paroleMs = _silenceMs = _ecouleMs = 0;
                _parle = _evaluation = _demandeFaite = _termine = false;
            }
        }

        /// <summary>Audio du micro, 16 kHz mono, au fil de la capture (thread NAudio).</summary>
        public void Ajouter(float[] echantillons)
        {
            if (_vad == null || _termine) return;
            lock (_reste)
            {
                _reste.AddRange(echantillons);
                while (_reste.Count >= Fenetre && !_termine)
                {
                    var fen = _reste.GetRange(0, Fenetre).ToArray();
                    _reste.RemoveRange(0, Fenetre);
                    TraiterFenetre(fen);
                }
            }
        }

        private void TraiterFenetre(float[] fen)
        {
            var p = ProbabiliteVoix(fen);
            const int ms = Fenetre * 1000 / Taux;   // 32

            _ecouleMs += ms;
            if (_paroleMs < ParoleMinMs && _ecouleMs >= AttenteMaxMs)
            {
                Terminer();
                return;
            }

            if (p >= SeuilVoix)
            {
                _parle = true;
                _paroleMs += ms;
                _silenceMs = 0;
                _demandeFaite = false;
            }
            else if (_parle)
            {
                _silenceMs += ms;
            }

            if (_parle || _paroleMs > 0)
            {
                _audioTour.AddRange(fen);
                if (_audioTour.Count > EchantillonsTour) _audioTour.RemoveRange(0, _audioTour.Count - EchantillonsTour);
            }

            if (_paroleMs < ParoleMinMs || _silenceMs == 0) return;

            if (_silenceMs >= SilenceMaxMs)
            {
                Terminer();
                return;
            }

            // Une pause : Smart Turn juge si la phrase est finie. Hors du thread audio (~30-60 ms),
            // une seule évaluation à la fois, une seule par pause.
            if (_silenceMs >= PauseMs && !_demandeFaite && !_evaluation)
            {
                _demandeFaite = true;
                _evaluation = true;
                var audio = _audioTour.ToArray();
                Task.Run(() =>
                {
                    try
                    {
                        var fini = ProbabiliteFin(audio) > 0.5f;
                        lock (_reste)
                        {
                            // La parole a repris pendant l'évaluation : le verdict ne vaut plus.
                            if (fini && _silenceMs > 0 && !_termine) Terminer();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[DetecteurTour] Smart Turn : {ex.Message}");
                    }
                    finally { _evaluation = false; }
                });
            }
        }

        private void Terminer()
        {
            if (_termine) return;
            _termine = true;
            ThreadPool.QueueUserWorkItem(_ => FinDeTour?.Invoke());
        }

        // ── Silero VAD ─────────────────────────────────────────────────────────

        private float ProbabiliteVoix(float[] fen)
        {
            var entree = new float[Contexte + Fenetre];
            Array.Copy(_contexte, entree, Contexte);
            Array.Copy(fen, 0, entree, Contexte, Fenetre);
            Array.Copy(fen, Fenetre - Contexte, _contexte, 0, Contexte);

            var entrees = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(entree, new[] { 1, Contexte + Fenetre })),
                NamedOnnxValue.CreateFromTensor("state", new DenseTensor<float>((float[])_etat.Clone(), new[] { 2, 1, 128 })),
                NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new long[] { Taux }, Array.Empty<int>()))
            };
            using var sorties = _vad!.Run(entrees);
            float p = 0;
            foreach (var s in sorties)
            {
                if (s.Name == "output") p = s.AsTensor<float>().GetValue(0);
                else if (s.Name == "stateN")
                {
                    var t = s.AsTensor<float>();
                    for (int i = 0; i < _etat.Length; i++) _etat[i] = t.GetValue(i);
                }
            }
            return p;
        }

        /// <summary>Millisecondes de voix (Silero) dans un morceau d'audio — le tri avant Whisper,
        /// indépendant du volume : une voix douce ou lointaine compte, un bruit fort non.</summary>
        public static int MsDeParole(float[] audio)
        {
            if (!Charge) return -1;
            var d = new DetecteurTour();
            return d.ProbabilitesVoix(audio).Count(p => p >= 0.5f) * (Fenetre * 1000 / Taux);
        }

        /// <summary>Probabilité de voix de chaque fenêtre de 32 ms d'un enregistrement (essais).</summary>
        public float[] ProbabilitesVoix(float[] audio)
        {
            Reinitialiser();
            var r = new List<float>();
            for (int i = 0; i + Fenetre <= audio.Length; i += Fenetre)
                r.Add(ProbabiliteVoix(audio.AsSpan(i, Fenetre).ToArray()));
            return r.ToArray();
        }

        // ── Smart Turn ─────────────────────────────────────────────────────────

        /// <summary>Probabilité que la phrase soit finie, sur les 8 dernières secondes.</summary>
        public static float ProbabiliteFin(float[] audio)
        {
            var feats = CaracteristiquesWhisper(audio);
            var entree = NamedOnnxValue.CreateFromTensor("input_features",
                new DenseTensor<float>(feats, new[] { 1, NbMel, NbTrames }));
            using var sorties = _tour!.Run(new[] { entree });
            return sorties.First().AsTensor<float>().GetValue(0);
        }

        // Le log-mel de Whisper, comme WhisperFeatureExtractor(chunk_length=8) de transformers :
        // 8 s (zéros AVANT si plus court, fin gardée si plus long), audio normalisé (moyenne 0,
        // variance 1), TFD de 400 points tous les 160, fenêtre de Hann périodique, centrage par
        // réflexion, 80 bandes mel « slaney », log10, plancher à max − 8, puis (x + 4) / 4.
        private const int NbMel = 80, NbFft = 400, Pas = 160, NbTrames = 800, NbFreq = NbFft / 2 + 1;
        private static readonly Lazy<float[]> FiltresMel = new(CalculerFiltresMel);
        private static readonly Lazy<(float[] cos, float[] sin)> Trigo = new(() =>
        {
            var c = new float[NbFreq * NbFft]; var s = new float[NbFreq * NbFft];
            for (int k = 0; k < NbFreq; k++)
                for (int n = 0; n < NbFft; n++)
                {
                    var a = 2 * Math.PI * k * n / NbFft;
                    c[k * NbFft + n] = (float)Math.Cos(a); s[k * NbFft + n] = (float)Math.Sin(a);
                }
            return (c, s);
        });

        public static float[] CaracteristiquesWhisper(float[] audioBrut)
        {
            var x = new float[EchantillonsTour];
            if (audioBrut.Length >= EchantillonsTour)
                Array.Copy(audioBrut, audioBrut.Length - EchantillonsTour, x, 0, EchantillonsTour);
            else
                Array.Copy(audioBrut, 0, x, EchantillonsTour - audioBrut.Length, audioBrut.Length);

            double moy = 0; foreach (var v in x) moy += v; moy /= x.Length;
            double var_ = 0; foreach (var v in x) var_ += (v - moy) * (v - moy); var_ /= x.Length;
            var et = Math.Sqrt(var_ + 1e-7);
            for (int i = 0; i < x.Length; i++) x[i] = (float)((x[i] - moy) / et);

            // Centrage par réflexion (200 de chaque côté)
            int bord = NbFft / 2;
            var p = new float[x.Length + 2 * bord];
            Array.Copy(x, 0, p, bord, x.Length);
            for (int i = 0; i < bord; i++)
            {
                p[bord - 1 - i] = x[i + 1];
                p[bord + x.Length + i] = x[x.Length - 2 - i];
            }

            var hann = new float[NbFft];
            for (int n = 0; n < NbFft; n++) hann[n] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * n / NbFft));

            var (cos, sin) = Trigo.Value;
            var mel = FiltresMel.Value;           // [NbFreq, NbMel]
            var sortie = new float[NbMel * NbTrames];

            // La 801e trame est retirée par transformers. Trames en parallèle, produits vectorisés :
            // 245 ms → quelques dizaines de ms.
            System.Threading.Tasks.Parallel.For(0, NbTrames, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                () => (new float[NbFft], new float[NbFreq]),
                (t, _, tampons) =>
                {
                    var (trame, puissance) = tampons;
                    int debut = t * Pas;
                    for (int n = 0; n < NbFft; n++) trame[n] = p[debut + n] * hann[n];
                    var vt = MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(trame.AsSpan());
                    int w = System.Numerics.Vector<float>.Count, plein = vt.Length * w;
                    for (int k = 0; k < NbFreq; k++)
                    {
                        int b = k * NbFft;
                        var vc = MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(cos.AsSpan(b, NbFft));
                        var vs = MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(sin.AsSpan(b, NbFft));
                        var acRe = System.Numerics.Vector<float>.Zero; var acIm = System.Numerics.Vector<float>.Zero;
                        for (int i = 0; i < vt.Length; i++) { acRe += vt[i] * vc[i]; acIm += vt[i] * vs[i]; }
                        float re = System.Numerics.Vector.Sum(acRe), im = System.Numerics.Vector.Sum(acIm);
                        for (int n = plein; n < NbFft; n++) { re += trame[n] * cos[b + n]; im += trame[n] * sin[b + n]; }
                        puissance[k] = re * re + im * im;
                    }
                    for (int m = 0; m < NbMel; m++)
                    {
                        double s = 0;
                        for (int k = 0; k < NbFreq; k++) s += mel[k * NbMel + m] * puissance[k];
                        sortie[m * NbTrames + t] = (float)Math.Log10(Math.Max(s, 1e-10));
                    }
                    return tampons;
                },
                _ => { });

            double max = double.MinValue;
            foreach (var v in sortie) if (v > max) max = v;
            var plancher = max - 8;
            for (int i = 0; i < sortie.Length; i++)
                sortie[i] = (float)((Math.Max(sortie[i], plancher) + 4) / 4);
            return sortie;
        }

        private static float[] CalculerFiltresMel()
        {
            static double HzVersMel(double f) => f < 1000 ? 3 * f / 200 : 15 + Math.Log(f / 1000) * (27 / Math.Log(6.4));
            static double MelVersHz(double m) => m < 15 ? 200 * m / 3 : 1000 * Math.Exp((m - 15) * (Math.Log(6.4) / 27));

            double melMin = HzVersMel(0), melMax = HzVersMel(Taux / 2);
            var freqFiltres = new double[NbMel + 2];
            for (int i = 0; i < NbMel + 2; i++) freqFiltres[i] = MelVersHz(melMin + (melMax - melMin) * i / (NbMel + 1));
            var freqFft = new double[NbFreq];
            for (int k = 0; k < NbFreq; k++) freqFft[k] = (double)(Taux / 2) * k / (NbFreq - 1);

            var f = new float[NbFreq * NbMel];
            for (int m = 0; m < NbMel; m++)
            {
                double gauche = freqFiltres[m], centre = freqFiltres[m + 1], droite = freqFiltres[m + 2];
                double norme = 2.0 / (droite - gauche);
                for (int k = 0; k < NbFreq; k++)
                {
                    double desc = (freqFft[k] - gauche) / (centre - gauche);   // pente montante
                    double mont = (droite - freqFft[k]) / (droite - centre);   // pente descendante
                    f[k * NbMel + m] = (float)(Math.Max(0, Math.Min(desc, mont)) * norme);
                }
            }
            return f;
        }
    }
}
