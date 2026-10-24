using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MedCompanion.Services.Voice
{
    /// <summary>
    /// Entend le prénom « Élise » (24/10/2026), sur le processeur, sans passer par Whisper.
    ///
    /// La première veille par le prénom (retirée le matin même) faisait guetter « Élise » par Whisper :
    /// il attendait 2,5 s de silence, transcrivait, puis cherchait le mot dans le texte — trop lent.
    /// Ici, la chaîne d'openWakeWord (Apache 2.0) : un log-mel (melspectrogram.onnx), une empreinte
    /// de 96 nombres toutes les 80 ms (embedding_model.onnx, le speech_embedding de Google), et un
    /// petit classeur entraîné pour ce seul prénom sur ~200 voix françaises de synthèse (elise.onnx,
    /// atelier : N:\PosteTravail\essai-voix\eveil). Il juge les 16 dernières empreintes (1,28 s) :
    /// le prénom est reconnu ~0,1-0,2 s après avoir été dit.
    ///
    /// Reproduit à l'identique AudioFeatures._streaming_features d'openWakeWord : tranches de
    /// 1280 échantillons, log-mel sur les 1280 + 480 derniers (8 trames), transformation x/10 + 2,
    /// empreinte sur les 76 dernières trames. L'audio est passé en valeurs 16 bits (±32768), non normalisé.
    /// </summary>
    public sealed class DetecteurPrenom
    {
        private const int Tranche = 1280;                 // 80 ms à 16 kHz
        private const int TramesMel = 76, Bandes = 32, Dim = 96, NbEmpreintes = 16;

        public float Seuil { get; set; } = 0.5f;
        /// <summary>Après une détection, le prénom n'est plus guetté pendant ce temps.</summary>
        public int RefractaireMs { get; set; } = 2000;

        /// <summary>Score du classeur à chaque tranche de 80 ms (essais, réglage du seuil).</summary>
        public event Action<float>? Score;

        private static readonly object Verrou = new();
        private static InferenceSession? _mel, _empreinte, _classeur;
        private static bool _tente;

        private readonly List<float> _brut = new();       // audio en attente (valeurs 16 bits)
        private readonly List<float> _historique = new(); // les derniers échantillons pour le log-mel
        private readonly List<float[]> _mels = new();
        private readonly List<float[]> _empreintes = new();
        private int _refractaire;

        public static string Dossier => DetecteurTour.Dossier;

        public static bool Disponible
        {
            get
            {
                lock (Verrou)
                {
                    if (_classeur != null) return true;
                    if (_tente) return false;
                    return Charger(Dossier);
                }
            }
        }

        public static bool Charger(string dossier)
        {
            lock (Verrou)
            {
                if (_classeur != null) return true;
                _tente = true;
                try
                {
                    string Fichier(string n) => Path.Combine(dossier, n);
                    if (!File.Exists(Fichier("melspectrogram.onnx")) || !File.Exists(Fichier("embedding_model.onnx"))
                        || !File.Exists(Fichier("elise.onnx"))) return false;
                    var opt = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
                    _mel = new InferenceSession(Fichier("melspectrogram.onnx"), opt);
                    _empreinte = new InferenceSession(Fichier("embedding_model.onnx"), opt);
                    _classeur = new InferenceSession(Fichier("elise.onnx"), opt);
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[DetecteurPrenom] Modèles : {ex.Message}");
                    _mel = _empreinte = _classeur = null;
                    return false;
                }
            }
        }

        public void Reinitialiser()
        {
            _brut.Clear(); _historique.Clear(); _mels.Clear(); _empreintes.Clear();
            for (int i = 0; i < TramesMel; i++) _mels.Add(Enumerable.Repeat(1f, Bandes).ToArray());
            _refractaire = 0;
        }

        /// <summary>Audio 16 kHz mono (−1..1). Vrai si le prénom vient d'être dit.</summary>
        public bool Ajouter(ReadOnlySpan<float> echantillons)
        {
            if (_classeur == null) return false;
            if (_mels.Count == 0) Reinitialiser();
            foreach (var v in echantillons) _brut.Add(v * 32767f);

            bool entendu = false;
            while (_brut.Count >= Tranche)
            {
                _historique.AddRange(_brut.GetRange(0, Tranche));
                _brut.RemoveRange(0, Tranche);
                if (_historique.Count > Tranche + 480) _historique.RemoveRange(0, _historique.Count - (Tranche + 480));
                if (_historique.Count < Tranche + 480) continue;   // les 30 premières ms

                foreach (var trame in LogMel(_historique.ToArray())) _mels.Add(trame);
                if (_mels.Count > 970) _mels.RemoveRange(0, _mels.Count - 970);
                _empreintes.Add(Empreinte(_mels.Skip(_mels.Count - TramesMel).ToList()));
                if (_empreintes.Count > 120) _empreintes.RemoveAt(0);

                if (_refractaire > 0) { _refractaire -= Tranche * 1000 / 16000; continue; }
                if (_empreintes.Count < NbEmpreintes) continue;

                var s = Classer(_empreintes.Skip(_empreintes.Count - NbEmpreintes));
                Score?.Invoke(s);
                if (s >= Seuil)
                {
                    entendu = true;
                    _refractaire = RefractaireMs;
                }
            }
            return entendu;
        }

        private static IEnumerable<float[]> LogMel(float[] audio)
        {
            var entree = NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(audio, new[] { 1, audio.Length }));
            using var r = _mel!.Run(new[] { entree });
            var t = r.First().AsTensor<float>();                 // [1, 1, trames, 32]
            int trames = t.Dimensions[2];
            for (int i = 0; i < trames; i++)
            {
                var f = new float[Bandes];
                for (int b = 0; b < Bandes; b++) f[b] = t[0, 0, i, b] / 10f + 2f;
                yield return f;
            }
        }

        private static float[] Empreinte(List<float[]> mels)
        {
            var donnees = new float[TramesMel * Bandes];
            for (int i = 0; i < TramesMel; i++) Array.Copy(mels[i], 0, donnees, i * Bandes, Bandes);
            var entree = NamedOnnxValue.CreateFromTensor("input_1", new DenseTensor<float>(donnees, new[] { 1, TramesMel, Bandes, 1 }));
            using var r = _empreinte!.Run(new[] { entree });
            return r.First().AsTensor<float>().ToArray();       // [1, 1, 1, 96]
        }

        private static float Classer(IEnumerable<float[]> empreintes)
        {
            var donnees = empreintes.SelectMany(e => e).ToArray();
            var entree = NamedOnnxValue.CreateFromTensor("empreintes", new DenseTensor<float>(donnees, new[] { 1, NbEmpreintes, Dim }));
            using var r = _classeur!.Run(new[] { entree });
            return r.First().AsTensor<float>().GetValue(0);
        }
    }
}
