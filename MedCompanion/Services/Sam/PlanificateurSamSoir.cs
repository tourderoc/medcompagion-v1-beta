using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MedCompanion.Models.Journee;
using MedCompanion.Services.Journee;
using MedCompanion.Services.Systeme;

namespace MedCompanion.Services.Sam
{
    /// <summary>
    /// Binôme Sam + Élise en fin de journée (PLAN_SAM_INTERNE.md §4 Mission 4) :
    ///  - Vérifie toutes les 5 minutes, une fois les consultations finies (Moment.Soir, même règle
    ///    déterministe que PlanificateurApprentissage).
    ///  - Pour chaque séance captée par Sam et restée sans note officielle dans JourneeService :
    ///      1. Si une note a finalement été enregistrée entre-temps → supprime le tampon brut.
    ///      2. Sinon → demande à Qwen 4 (5060 Ti) de rédiger un brouillon structuré dans brouillons_sam/,
    ///         puis supprime immédiatement la transcription brute (hygiène RGPD).
    ///  - FermetureSoirService attend que ce planificateur soit au repos avant la mise en veille S3.
    /// </summary>
    public sealed class PlanificateurSamSoir : IDisposable
    {
        private readonly SamStockageService _stockage;
        private readonly SamAnalyseService _analyse;
        private readonly Func<bool> _medOccupe;
        private readonly DispatcherTimer _minuteur;
        private DateTime _dernierEssai = DateTime.MinValue;
        private bool _enCours;
        private bool _dispose;

        public event Action<string>? Statut;

        public bool EnCours => _enCours;
        public bool ADesSeancesEnAttente => _stockage.ListerSeancesEnAttente().Count > 0;

        public PlanificateurSamSoir(
            SamStockageService stockage,
            SamAnalyseService analyse,
            Func<bool> medOccupe)
        {
            _stockage = stockage;
            _analyse = analyse;
            _medOccupe = medOccupe;

            _minuteur = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _minuteur.Tick += async (_, _) => await VerifierAsync();
        }

        public void Demarrer() => _minuteur.Start();

        public void Dispose()
        {
            if (_dispose) return;
            _dispose = true;
            _minuteur.Stop();
        }

        public Task VerifierMaintenantAsync() => VerifierAsync(forcerHorsDelai: true);

        private async Task VerifierAsync(bool forcerHorsDelai = false)
        {
            if (_dispose || _enCours) return;
            if (!forcerHorsDelai && DateTime.Now - _dernierEssai < TimeSpan.FromMinutes(20)) return;
            if (_medOccupe()) return;

            var enAttente = _stockage.ListerSeancesEnAttente();
            if (enAttente.Count == 0) return;

            try
            {
                var fil = await Task.Run(() => JourneeService.Instance.Calculer(DateTime.Today, avecHorsAgenda: false));
                var rdvs = fil.RendezVous.Where(r => r.Etat != EtatRendezVous.Annule).ToList();
                var moment = EliseConsigne.DeduireMoment(rdvs, DateTime.Now);
                var resteAVoir = rdvs.Any(r => r.Etat is EtatRendezVous.AVenir or EtatRendezVous.EnCours);

                // On ne traite les séances du jour qu'une fois les consultations terminées (Moment.Soir),
                // et les séances d'un jour précédent dès qu'on n'est pas en pleine journée.
                var aTraiter = enAttente.Where(s =>
                    s.DateSeance.Date < DateTime.Today
                        ? moment != EliseConsigne.Moment.Journee
                        : (moment == EliseConsigne.Moment.Soir && !resteAVoir))
                    .ToList();

                if (aTraiter.Count == 0) return;

                _dernierEssai = DateTime.Now;
                _enCours = true;

                using var eveil = new AntiVeille();
                int crees = 0;

                foreach (var seance in aTraiter)
                {
                    if (_dispose || _medOccupe()) break;

                    // Vérifier une dernière fois si une note officielle a été écrite pour ce patient ce jour-là
                    var filJour = await Task.Run(() => JourneeService.Instance.Calculer(seance.DateSeance.Date));
                    var aUneNote = filJour.RendezVous.Any(r =>
                        string.Equals(r.Dossier, seance.PatientDossier, StringComparison.OrdinalIgnoreCase)
                        && r.Etat == EtatRendezVous.Termine)
                        || filJour.HorsAgenda.Any(h =>
                            string.Equals(h.Dossier, seance.PatientDossier, StringComparison.OrdinalIgnoreCase));

                    if (aUneNote)
                    {
                        SamStockageService.SupprimerSeanceEnAttente(seance.CheminFichier);
                        SamStockageService.Journaliser($"🧹 Séance du {seance.DateSeance:dd/MM HH:mm} déjà notée : transcription brute purgée.");
                        continue;
                    }

                    Statut?.Invoke($"🩺 Sam prépare le brouillon de fin de journée ({seance.PatientNom})…");
                    var (ok, resume, erreur) = await _analyse.GenererBrouillonSoirAsync(seance, CancellationToken.None);
                    if (!ok)
                    {
                        SamStockageService.Journaliser($"⚠️ Échec brouillon du soir : {erreur}");
                        continue;
                    }

                    var brouillon = new SamBrouillon
                    {
                        PatientDossier = seance.PatientDossier,
                        PatientNom = seance.PatientNom,
                        DateSeance = seance.DateSeance,
                        GenereLe = DateTime.Now,
                        ResumeStructure = resume,
                        PointsCles = seance.PointsTempsReel,
                        Anticipations = seance.Anticipations,
                        MicroUtilise = seance.MicroUtilise,
                        DureeParoleSecondes = seance.DureeParoleSecondes,
                        NbMots = seance.NbMots,
                        NiveauMoyenDb = seance.NiveauMoyenDb
                    };

                    _stockage.EnregistrerBrouillon(brouillon);
                    // Hygiène RGPD : suppression immédiate de la transcription brute une fois le brouillon écrit.
                    SamStockageService.SupprimerSeanceEnAttente(seance.CheminFichier);
                    SamStockageService.Journaliser($"📋 Brouillon structuré prêt pour la séance du {seance.DateSeance:dd/MM HH:mm} (verbatim purgé).");
                    crees++;
                }

                if (crees > 0)
                    Statut?.Invoke($"🩺 Sam a préparé {crees} brouillon{(crees > 1 ? "s" : "")} de consultation (en attente de votre validation).");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PlanificateurSamSoir] {ex.Message}");
            }
            finally
            {
                _enCours = false;
            }
        }
    }
}
