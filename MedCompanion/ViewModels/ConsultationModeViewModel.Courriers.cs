using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using MedCompanion.Commands;
using MedCompanion.Services;
using MedCompanion.Services.Courriers;

namespace MedCompanion.ViewModels
{
    /// <summary>
    /// L'intercalaire Courriers de l'onglet DOCS (PLAN_COURRIERS_CONSULTATION.md) : une cartouche
    /// par courrier enregistré (date, type), le PDF au clic, le début du courrier au survol.
    /// </summary>
    public partial class ConsultationModeViewModel
    {
        private LetterService? _courriersLetterService;
        private DocxToPdfService? _courriersDocxToPdf;
        private LetterRatingService? _courriersNotes;
        private ICommand? _openCourrierPdfCommand;

        // ── Courriers à noter (étape 4) ──────────────────────────────────────
        // Compteur sur la carte Courriers du panneau Med, en attendant qu'Élise le dise au
        // récapitulatif du soir : personnalisés, 7 derniers jours, destinataire sous son quota.

        private int _nbCourriersANoter;
        public bool HasCourriersANoter => _nbCourriersANoter > 0;
        public string CourriersANoterTexte => _nbCourriersANoter == 1 ? "★ 1 courrier à noter" : $"★ {_nbCourriersANoter} courriers à noter";

        private ICommand? _ouvrirCourriersANoterCommand;
        public ICommand OuvrirCourriersANoterCommand
            => _ouvrirCourriersANoterCommand ??= new RelayCommand(async _ => await OuvrirCourriersANoterAsync());

        /// <summary>Recompte, hors du fil de l'interface : le parcours touche tous les dossiers.</summary>
        public async Task ActualiserCourriersANoterAsync()
        {
            if (_courriersNotes == null || _currentPatient == null) return;
            var racine = Path.GetDirectoryName(_currentPatient.DirectoryPath);
            if (racine == null) return;
            var notes = _courriersNotes;
            try
            {
                var liste = await Task.Run(() => ApprentissageCourriers.ANoter(racine, notes));
                _nbCourriersANoter = liste.Count;
                OnPropertyChanged(nameof(HasCourriersANoter));
                OnPropertyChanged(nameof(CourriersANoterTexte));
            }
            catch { /* le compteur ne doit jamais gêner la consultation */ }
        }

        private async Task OuvrirCourriersANoterAsync()
        {
            if (_courriersNotes == null || _currentPatient == null) return;
            var racine = Path.GetDirectoryName(_currentPatient.DirectoryPath);
            if (racine == null) return;
            var notes = _courriersNotes;
            var liste = await Task.Run(() => ApprentissageCourriers.ANoter(racine, notes));
            var cartouches = liste.Select(c => new CourrierCartouche(
                new CourrierDossierItem
                {
                    Date = c.Date, Type = c.Objet, Destinataire = $"{c.Patient} — {c.Destinataire}", CheminMd = c.CheminMd,
                    Resume = ""
                }, notes, c.Patient)).ToList();

            var fenetre = new Views.Consultation.Courrier.CourriersANoterWindow(cartouches,
                item => _ = OuvrirCourrierPdfAsync(item)) { Owner = Application.Current?.MainWindow };
            fenetre.Closed += (_, _) => { LoadCourriersDossier(); };
            fenetre.Show();
        }

        public ObservableCollection<CourrierCartouche> CourriersDossier { get; } = new();
        public bool HasCourriersDossier => CourriersDossier.Count > 0;
        public bool HasNoCourriersDossier => !HasCourriersDossier;

        public ICommand OpenCourrierPdfCommand
            => _openCourrierPdfCommand ??= new RelayCommand(async p => await OuvrirCourrierPdfAsync((p as CourrierCartouche)?.Item));

        private ICommand? _deleteCourrierCommand;
        public ICommand DeleteCourrierCommand
            => _deleteCourrierCommand ??= new RelayCommand(p => SupprimerCourrier((p as CourrierCartouche)?.Item));

        /// <summary>Un courrier a été supprimé : MainWindow rafraîchit l'onglet Courriers de la Console.</summary>
        public event EventHandler? CourrierSupprime;

        /// <summary>✏ sur une cartouche : rouvrir ce courrier dans la fenêtre Courrier (traité par la vue).</summary>
        public event EventHandler<CourrierDossierItem>? ModifierCourrierDemande;

        private ICommand? _modifierCourrierCommand;
        public ICommand ModifierCourrierCommand
            => _modifierCourrierCommand ??= new RelayCommand(p =>
            {
                if ((p as CourrierCartouche)?.Item is { } item) ModifierCourrierDemande?.Invoke(this, item);
            });

        /// <summary>
        /// Les mêmes fichiers que la suppression du mode Console (.md, .docx, .meta.json), plus le
        /// PDF que la cartouche a pu créer.
        /// </summary>
        private void SupprimerCourrier(CourrierDossierItem? courrier)
        {
            if (courrier == null) return;
            var r = MessageBox.Show(
                $"Supprimer ce courrier ?\n\n{courrier.Type}\n{courrier.DateTexte}\n\nLe fichier est effacé du dossier du patient.",
                "Supprimer le courrier", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) return;

            try
            {
                foreach (var chemin in new[] { courrier.CheminMd, courrier.CheminDocx, courrier.CheminPdf, courrier.CheminMd + ".meta.json",
                                                  ApprentissageCourriers.Chemin(courrier.CheminMd) })
                    if (File.Exists(chemin)) File.Delete(chemin);
                _courriersNotes?.DeleteRating(courrier.CheminMd); // un courrier effacé n'apprend plus rien
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Suppression impossible (fichier ouvert dans Word ou le lecteur PDF ?) :\n{ex.Message}",
                                "Courrier", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            LoadCourriersDossier();
            CourrierSupprime?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Les services du PDF : ceux du mode Console, pour un document identique.</summary>
        public void InjectCourrierServices(LetterService letterService, DocxToPdfService docxToPdf, LetterRatingService? notes = null)
        {
            _courriersLetterService = letterService;
            _courriersDocxToPdf = docxToPdf;
            _courriersNotes = notes;
        }

        public void LoadCourriersDossier()
        {
            CourriersDossier.Clear();
            if (_currentPatient != null && !string.IsNullOrEmpty(_currentPatient.DirectoryPath))
                foreach (var c in CourriersDossierService.Lister(_currentPatient.DirectoryPath, _currentPatient.Prenom))
                {
                    var cartouche = new CourrierCartouche(c, _courriersNotes, _currentPatient.NomComplet);
                    cartouche.Notee += (_, _) => _ = ActualiserCourriersANoterAsync();
                    CourriersDossier.Add(cartouche);
                }
            OnPropertyChanged(nameof(HasCourriersDossier));
            OnPropertyChanged(nameof(HasNoCourriersDossier));
            _ = ActualiserCourriersANoterAsync();
        }

        /// <summary>
        /// Le PDF s'il est à jour, sinon il est refait depuis le .docx — lui-même refait depuis le
        /// .md pour un courrier ancien qui n'en a pas. La conversion passe par LibreOffice et prend
        /// quelques secondes : hors du fil de l'interface.
        /// </summary>
        private async Task OuvrirCourrierPdfAsync(CourrierDossierItem? courrier)
        {
            if (courrier == null) return;
            try
            {
                var pdf = courrier.CheminPdf;
                var docx = courrier.CheminDocx;
                var aJour = File.Exists(pdf) && (!File.Exists(docx) || File.GetLastWriteTime(pdf) >= File.GetLastWriteTime(docx))
                            && File.GetLastWriteTime(pdf) >= File.GetLastWriteTime(courrier.CheminMd);

                if (!aJour)
                {
                    if (_courriersLetterService == null || _courriersDocxToPdf == null)
                    {
                        MessageBox.Show("Le PDF de ce courrier n'existe pas encore et ne peut pas être créé ici.",
                                        "Courrier", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }

                    var nomComplet = _currentPatient?.NomComplet ?? "";
                    var ok = await Task.Run(() =>
                    {
                        if (!File.Exists(docx) || File.GetLastWriteTime(docx) < File.GetLastWriteTime(courrier.CheminMd))
                        {
                            var (okDocx, _, cheminDocx) = _courriersLetterService.ExportToDocx(
                                nomComplet, File.ReadAllText(courrier.CheminMd), courrier.CheminMd);
                            if (!okDocx) return false;
                            docx = cheminDocx;
                        }
                        return _courriersDocxToPdf.ConvertDocxToPdf(docx, pdf);
                    });

                    if (!ok)
                    {
                        MessageBox.Show("La conversion du courrier en PDF a échoué.", "Courrier",
                                        MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                Process.Start(new ProcessStartInfo(pdf) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Impossible d'ouvrir le courrier :\n{ex.Message}", "Courrier",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
