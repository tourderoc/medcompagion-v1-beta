using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MedCompanion.Models.Journee;
using MedCompanion.Services.Journee;
using MedCompanion.Services.Systeme;

namespace MedCompanion.Services.Courriers
{
    /// <summary>
    /// Lance l'apprentissage des courriers quand la journée de consultations est finie — c'est le
    /// rôle d'Élise, la secrétaire, qui tient l'agenda (décision du médecin, 26/10/2026).
    ///
    /// LA DÉCISION EST UN CALCUL, JAMAIS UNE LECTURE DU MODÈLE : le médecin a constaté qu'Élise
    /// peut se tromper d'heure en parlant. Ici, l'heure vient de l'horloge du PC et les
    /// rendez-vous du fil de la journée (<see cref="JourneeService"/>), avec la même règle que le
    /// moment « Soir » d'Élise (<see cref="EliseConsigne.DeduireMoment"/>).
    ///
    /// Conditions, vérifiées toutes les 5 minutes :
    /// 1. Des courriers notés restent à apprendre (sinon rien, et aucun modèle n'est chargé).
    /// 2. Plus aucun rendez-vous à venir ni en cours, et 30 minutes passées après la fin du dernier.
    /// 3. Med au repos : ni rédaction, ni dictée en cours — on ne change pas de modèle sous les doigts.
    /// Rattrapage : des notes d'un jour précédent jamais apprises (PC en veille, éteint, jour
    /// sans agenda) sont apprises dès qu'on n'est pas en pleine journée de consultations.
    ///
    /// Pendant le travail, le PC ne se met pas en veille (<see cref="AntiVeille"/>).
    /// </summary>
    public class PlanificateurApprentissage
    {
        private readonly MemoireCourrierService _memoire;
        private readonly LetterRatingService _notes;
        private readonly Func<bool> _medOccupe;
        private readonly DispatcherTimer _minuteur;
        private DateTime _dernierEssai = DateTime.MinValue;

        /// <summary>Ce qui se passe, pour la barre d'état (et plus tard pour Élise).</summary>
        public event Action<string>? Statut;

        public PlanificateurApprentissage(MemoireCourrierService memoire, LetterRatingService notes, Func<bool> medOccupe)
        {
            _memoire = memoire;
            _notes = notes;
            _medOccupe = medOccupe;
            _minuteur = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _minuteur.Tick += async (_, _) => await VerifierAsync();
        }

        public void Demarrer()
        {
            _minuteur.Start();
            // Premier regard deux minutes après l'ouverture : le temps que l'application se pose.
            var premier = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            premier.Tick += async (_, _) => { premier.Stop(); await VerifierAsync(); };
            premier.Start();
        }

        /// <summary>Pourquoi lancer maintenant, ou null s'il ne faut pas. Public pour être vérifiable.</summary>
        public static string? Raison(DateTime maintenant, System.Collections.Generic.List<RendezVousDuJour> rdvs,
                                     bool notesDuJour, bool notesAnciennes, bool medOccupe)
        {
            if (medOccupe || (!notesDuJour && !notesAnciennes)) return null;

            var moment = EliseConsigne.DeduireMoment(rdvs, maintenant);
            var resteAVoir = rdvs.Any(r => r.Etat is EtatRendezVous.AVenir or EtatRendezVous.EnCours);

            if (moment == EliseConsigne.Moment.Soir && !resteAVoir)
                return "consultations du jour terminées";

            // Rattrapage : jamais en pleine journée de consultations.
            if (notesAnciennes && moment != EliseConsigne.Moment.Journee)
                return "rattrapage de notes non apprises";

            return null;
        }

        /// <summary>Regarder tout de suite s'il y a à apprendre (réveil du matin : rattrapage).</summary>
        public Task VerifierMaintenantAsync() => VerifierAsync();

        private async Task VerifierAsync()
        {
            if (_memoire.EnCours) return;
            if (DateTime.Now - _dernierEssai < TimeSpan.FromMinutes(30)) return; // un échec ne boucle pas

            try
            {
                var aFaire = _memoire.AApprendre();
                if (aFaire.Count == 0) return;

                var notes = aFaire.SelectMany(g => g.Value).Select(x => x.note.RatingDate).ToList();
                var notesDuJour = notes.Any(d => d.Date == DateTime.Today);
                var notesAnciennes = notes.Any(d => d.Date < DateTime.Today);

                var fil = JourneeService.Instance.Calculer(DateTime.Today);
                var rdvs = fil.RendezVous.Where(r => r.Etat != EtatRendezVous.Annule).ToList();

                var raison = Raison(DateTime.Now, rdvs, notesDuJour, notesAnciennes, _medOccupe());
                if (raison == null) return;

                _dernierEssai = DateTime.Now;
                await LancerAsync(raison);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PlanificateurApprentissage] {ex.Message}");
            }
        }

        /// <summary>Lance l'apprentissage, PC tenu éveillé. Aussi pour « Apprendre maintenant ».</summary>
        public async Task<(bool success, string? resume, string? error)> LancerAsync(string raison)
        {
            Statut?.Invoke($"🧠 Mémoire courrier : apprentissage lancé ({raison})...");
            using var eveil = new AntiVeille();
            var (ok, resume, erreur) = await _memoire.ApprendreAsync(s => Statut?.Invoke(s), CancellationToken.None);
            Statut?.Invoke(ok
                ? $"🧠 Mémoire courrier à jour{(resume != null ? " — " + resume : "")}."
                : $"⚠️ Mémoire courrier : {erreur}");
            return (ok, resume, erreur);
        }
    }
}
