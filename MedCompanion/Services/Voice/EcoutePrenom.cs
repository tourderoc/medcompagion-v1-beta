using System;
using System.Collections.Generic;
using NAudio.Wave;

namespace MedCompanion.Services.Voice
{
    /// <summary>
    /// Veille du poste de Med : le micro ouvert en tâche de fond, seul <see cref="DetecteurPrenom"/>
    /// l'écoute — rien n'est enregistré ni transcrit. Quand « Élise » est entendu, <see cref="Entendu"/>
    /// est levé et la suite de la phrase est gardée (<see cref="PrendreSuite"/>) le temps que la
    /// transcription démarre : « Élise, qui est le prochain ? » dit d'une traite n'y perd rien.
    /// </summary>
    public sealed class EcoutePrenom : IDisposable
    {
        private readonly DetecteurPrenom _detecteur = new();
        private readonly object _verrou = new();
        private WaveInEvent? _micro;
        private List<float>? _suite;      // audio depuis la détection, null hors détection
        private readonly Queue<float> _recent = new();   // les 2,5 dernières secondes

        /// <summary>Les 2,5 s qui précédaient la détection : le prénom, à faire relire par Whisper.</summary>
        public float[] DernierPrenom { get; private set; } = Array.Empty<float>();

        /// <summary>Le prénom vient d'être dit (thread audio).</summary>
        public event Action? Entendu;

        public bool Active => _micro != null;

        public float Seuil { get => _detecteur.Seuil; set => _detecteur.Seuil = value; }

        public void Demarrer(int? micro)
        {
            if (_micro != null || !DetecteurPrenom.Disponible) return;
            _detecteur.Reinitialiser();
            lock (_verrou) _suite = null;
            var m = new WaveInEvent
            {
                DeviceNumber = micro ?? 0,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 80,
                NumberOfBuffers = 4
            };
            m.DataAvailable += SurAudio;
            try { m.StartRecording(); _micro = m; }
            catch { m.Dispose(); }
        }

        public void Arreter()
        {
            var m = _micro; _micro = null;
            if (m == null) return;
            m.DataAvailable -= SurAudio;
            try { m.StopRecording(); } catch { }
            m.Dispose();
        }

        /// <summary>L'audio entendu depuis le prénom (16 kHz, −1..1), et fin de la mise de côté.</summary>
        public float[] PrendreSuite()
        {
            lock (_verrou)
            {
                var s = _suite?.ToArray() ?? Array.Empty<float>();
                _suite = null;
                return s;
            }
        }

        private void SurAudio(object? sender, WaveInEventArgs e)
        {
            var n = e.BytesRecorded / 2;
            var x = new float[n];
            for (int i = 0; i < n; i++) x[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;

            lock (_verrou)
            {
                if (_suite != null)
                {
                    _suite.AddRange(x);
                    if (_suite.Count > 16000 * 5) _suite = null;   // personne ne l'a reprise
                    return;
                }
            }
            foreach (var v in x) _recent.Enqueue(v);
            while (_recent.Count > 40000) _recent.Dequeue();
            try
            {
                if (_detecteur.Ajouter(Amplifier(x)))
                {
                    DernierPrenom = _recent.ToArray();
                    lock (_verrou) _suite = new List<float>();
                    Entendu?.Invoke();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[EcoutePrenom] {ex.Message}");
            }
        }

        // Gain automatique, pour le détecteur seulement (Whisper reçoit le son tel quel). Le détecteur
        // a appris des « Élise » à niveau franc (crête 0,15 à 1) ; dit à voix basse, le prénom arrivait
        // bien en dessous et il fallait élever la voix (24/10/2026). L'enveloppe suit les crêtes
        // récentes (demi-vie ~2 s) ; le gain ramène la voix vers 0,5 de crête, ×6 au plus.
        private float _enveloppe = 0.05f;
        private float[] Amplifier(float[] x)
        {
            float crete = 0;
            foreach (var v in x) crete = Math.Max(crete, Math.Abs(v));
            _enveloppe = Math.Max(crete, _enveloppe * 0.97f);
            var gain = Math.Clamp(0.5f / Math.Max(_enveloppe, 1e-4f), 1f, 6f);
            if (gain <= 1.01f) return x;
            var y = new float[x.Length];
            for (int i = 0; i < x.Length; i++) y[i] = Math.Clamp(x[i] * gain, -1f, 1f);
            return y;
        }

        public void Dispose() => Arreter();
    }
}
