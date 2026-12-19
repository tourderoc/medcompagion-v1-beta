using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using MedCompanion.Commands;
using MedCompanion.Helpers;
using MedCompanion.Models;
using MedCompanion.Services;
using MedCompanion.Services.Carte;
using MedCompanion.Services.Courriers;

namespace MedCompanion.ViewModels;

/// <summary>Un type de courrier dans la liste de gauche, avec ses champs de saisie.</summary>
public class CourrierTypeChoix : ObservableObject
{
    public CourrierType Type { get; }
    public CourrierTypeChoix(CourrierType type) { Type = type; }

    public string Libelle => Type.Libelle;
    public bool DemandeMedicament => Type.DemandeMedicament;

    private bool _estCoche;
    public bool EstCoche { get => _estCoche; set => SetProperty(ref _estCoche, value); }

    private string _motif = "";
    public string Motif { get => _motif; set => SetProperty(ref _motif, value); }

    private string _medicament = "";
    public string Medicament { get => _medicament; set => SetProperty(ref _medicament, value); }

    private string _precisions = "";
    public string Precisions { get => _precisions; set => SetProperty(ref _precisions, value); }

    public bool DemandeAntecedents => Type.DemandeAntecedents;

    private string _antecedents = "";
    public string Antecedents
    {
        get => _antecedents;
        set { if (SetProperty(ref _antecedents, value)) OnPropertyChanged(nameof(RappelCardiaque)); }
    }

    /// <summary>
    /// Avant un traitement, le cardiologue attend d'abord les antécédents cardiaques. Rappel
    /// seulement : le médecin sait si la question a été posée.
    /// </summary>
    public bool RappelCardiaque => Type.EstCardio && !System.Text.RegularExpressions.Regex.IsMatch(
        Antecedents, @"cardi|c(œ|oe)ur|malaise|syncope|palpitation|mort subite|souffle|\bqt\b|arythm",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}

/// <summary>Un destinataire du courrier personnalisé, en bouton.</summary>
public class DestinataireChoix : ObservableObject
{
    public Destinataire Destinataire { get; }
    public DestinataireChoix(Destinataire d) { Destinataire = d; }
    public string Libelle => Destinataire.Libelle;

    private bool _estChoisi;
    public bool EstChoisi { get => _estChoisi; set => SetProperty(ref _estChoisi, value); }
}

/// <summary>Une source du dossier que Med lira, décochable.</summary>
public class SourceChoix : ObservableObject
{
    public string Cle { get; }
    public string Libelle { get; }
    public SourceChoix(SourceContexte s) { Cle = s.Cle; Libelle = s.Libelle; }

    private bool _estCoche = true;
    public bool EstCoche { get => _estCoche; set => SetProperty(ref _estCoche, value); }
}

/// <summary>Un courrier produit, affiché à droite, modifiable, puis enregistré.</summary>
public class CourrierProduit : ObservableObject
{
    public CourrierProduit(string libelle, CourrierTypeRempli rempli, string? medicament,
                           string etapeId = Models.EtapesConsultation.EtapeCourrierType)
    {
        Libelle = libelle;
        Rempli = rempli;
        Medicament = medicament;
        EtapeId = etapeId;
        _objet = rempli.Objet;
    }

    public string Libelle { get; }
    public CourrierTypeRempli Rempli { get; }
    public string? Medicament { get; }
    private string? _destinataire;
    /// <summary>« À l'attention de » ; celui d'un courrier personnalisé peut être corrigé par le modèle.</summary>
    public string Destinataire
    {
        get => _destinataire ?? Rempli.Destinataire;
        set { if (value != Destinataire) { _destinataire = value; OnPropertyChanged(); EstEnregistre = false; } }
    }

    /// <summary>L'étape (donc le modèle) qui a écrit ce courrier : la retouche passe par la même.</summary>
    public string EtapeId { get; }

    private string _objet;
    /// <summary>Modifiable : celui d'un courrier personnalisé est proposé par le modèle.</summary>
    public string Objet { get => _objet; set { if (SetProperty(ref _objet, value)) EstEnregistre = false; } }

    private string _texte = "";
    public string Texte { get => _texte; set { if (SetProperty(ref _texte, value)) EstEnregistre = false; } }

    private bool _enCours;
    public bool EnCours { get => _enCours; set => SetProperty(ref _enCours, value); }

    private bool _estEnregistre;
    public bool EstEnregistre { get => _estEnregistre; set => SetProperty(ref _estEnregistre, value); }

    public string? CheminMd { get; set; }
    public string? CheminDocx { get; set; }

    // ── Apprentissage (étape 4) ──
    /// <summary>La première version de Med, avant les corrections du médecin.</summary>
    public string BrouillonMed { get; set; } = "";
    public string DestinataireCle { get; set; } = "";
    public string DestinataireLibelle { get; set; } = "";
    public string CeQueJeVeuxDire { get; set; } = "";
    public Dictionary<string, string> Options { get; set; } = new();
    public bool EstPersonnalise => Rempli.Personnalise;

    /// <summary>Ancien courrier rouvert sans données d'apprentissage : on ne lui en fabrique pas.</summary>
    public bool SansApprentissage { get; set; }

    private NotationEtoiles? _notation;
    /// <summary>Les étoiles, proposées une fois le courrier personnalisé enregistré.</summary>
    public NotationEtoiles? Notation { get => _notation; set => SetProperty(ref _notation, value); }

    public ObservableCollection<string> Alertes { get; } = new();

    /// <summary>Le courrier tel qu'il s'enregistre : en-tête posé par le programme, puis le corps.</summary>
    public string Markdown => $"À l'attention de : {Destinataire}\n\n# Objet : {Objet}\n\n{Texte.Trim()}\n";
}

/// <summary>
/// La fenêtre Courrier du mode Consultation (PLAN_COURRIERS_CONSULTATION.md). Étape 1 : les
/// courriers types. Le mode Console garde son propre circuit ; seuls le format et le dossier
/// d'enregistrement sont partagés.
/// </summary>
public class CourrierViewModel : ViewModelBase
{
    private readonly CourriersTypesService _typesService;
    private readonly CourrierRedactionService _redaction;
    private readonly LetterService _letterService;
    private readonly DocxToPdfService _docxToPdf;

    private PatientIndexEntry? _patient;
    private CancellationTokenSource? _cts;

    /// <summary>Un courrier vient d'être enregistré dans le dossier du patient.</summary>
    public event EventHandler? CourrierEnregistre;

    /// <summary>Envoyer ce .docx dans les pièces jointes de Pilotage (traité par la fenêtre principale).</summary>
    public event EventHandler<string>? EnvoiPilotageDemande;

    /// <summary>La fenêtre demande à être fermée.</summary>
    public event EventHandler? FermetureDemandee;

    private readonly Services.Voice.IVoiceInputService? _voix;
    private readonly LetterRatingService? _notes;

    /// <summary>Un courrier vient d'être noté : le compteur « à noter » se met à jour.</summary>
    public event EventHandler? CourrierNote;

    /// <summary>La mémoire courrier (étape 5), lue à chaque rédaction personnalisée.</summary>
    public MemoireCourrierService? Memoire { get; set; }

    public CourrierViewModel(CourriersTypesService typesService, CourrierRedactionService redaction,
                             LetterService letterService, DocxToPdfService docxToPdf,
                             Services.Voice.IVoiceInputService? voix = null, LetterRatingService? notes = null)
    {
        _notes = notes;
        _typesService = typesService;
        _redaction = redaction;
        _letterService = letterService;
        _docxToPdf = docxToPdf;
        _voix = voix;

        foreach (var d in Destinataires.Tous) DestinatairesChoix.Add(new DestinataireChoix(d));
        BasculerPersoCommand = new RelayCommand(_ => PersoOuvert = !PersoOuvert);
        ChoisirDestinataireCommand = new RelayCommand(p => ChoisirDestinataire(p as DestinataireChoix));
        RetoucherCommand = new RelayCommand(async _ => await RetoucherAsync(),
            _ => !IsBusy && CourrierAffiche != null && !string.IsNullOrWhiteSpace(ConsigneRetouche));
        DicterCommand = new RelayCommand(async _ => await BasculerDicteeAsync(), _ => _voix != null);
        if (_voix is Services.Voice.WhisperVoiceInputService whisper)
        {
            whisper.TexteRecu += t => Ui(() => CeQueJeVeuxDire = (CeQueJeVeuxDire.TrimEnd() + " " + t.Trim()).Trim());
            whisper.Occupe += (_, _) => Ui(() => StatusMessage = "⚠️ Whisper est déjà pris (dictée de consultation en cours).");
            whisper.Echec += msg => Ui(() => StatusMessage = $"❌ Micro : {msg}");
            whisper.RecordingStarted += (_, _) => Ui(() => EnDictee = true);
            whisper.RecordingStopped += (_, _) => Ui(() => EnDictee = false);
        }

        RedigerCommand = new RelayCommand(async _ => await RedigerAsync(), _ => PeutRediger());
        EnregistrerCommand = new RelayCommand(_ => Enregistrer(), _ => !IsBusy && Courriers.Any());
        ImprimerCommand = new RelayCommand(_ => Imprimer(), _ => !IsBusy && Courriers.Any());
        PdfCommand = new RelayCommand(_ => OuvrirPdf(), _ => !IsBusy && Courriers.Any());
        PilotageCommand = new RelayCommand(_ => EnvoyerPilotage(), _ => !IsBusy && Courriers.Any());
        FermerCommand = new RelayCommand(_ => Fermer());
        VerifierScolariteCommand = new RelayCommand(_ => VerifierScolarite(), _ => _patient != null);
        ChoisirSexeCommand = new RelayCommand(p => ChoisirSexe(p as string), _ => _patient != null && !IsBusy);
        BasculerTypesCommand = new RelayCommand(_ => TypesOuverts = !TypesOuverts);
        VoirContexteCommand = new RelayCommand(async _ => await VoirContexteAsync(), _ => _patient != null && !IsBusy);
    }

    // ── État ──────────────────────────────────────────────────────────────

    public ObservableCollection<CourrierTypeChoix> Types { get; } = new();
    public ObservableCollection<CourrierProduit> Courriers { get; } = new();

    private CourrierProduit? _courrierAffiche;
    public CourrierProduit? CourrierAffiche { get => _courrierAffiche; set => SetProperty(ref _courrierAffiche, value); }

    private string _titre = "";
    public string Titre { get => _titre; private set => SetProperty(ref _titre, value); }

    private FaitsPatient? _faits;

    private string _scolarite = "";
    public string Scolarite { get => _scolarite; private set => SetProperty(ref _scolarite, value); }

    private bool _scolariteAConfirmer;
    public bool ScolariteAConfirmer { get => _scolariteAConfirmer; private set => SetProperty(ref _scolariteAConfirmer, value); }

    private bool _explorationTnd;
    public bool ExplorationTnd { get => _explorationTnd; set => SetProperty(ref _explorationTnd, value); }

    /// <summary>La case TND ne s'affiche que si un type coché en tient compte.</summary>
    public bool TndPertinent => TypesOuverts && Types.Any(t => t.EstCoche && t.Type.ConnaitTnd);

    /// <summary>
    /// La liste des courriers types se déroule au clic : repliée, elle laisse la place aux
    /// autres sortes de courrier (personnalisé, à venir).
    /// </summary>
    private bool _typesOuverts;
    public bool TypesOuverts
    {
        get => _typesOuverts;
        set
        {
            if (!SetProperty(ref _typesOuverts, value)) return;
            if (value) PersoOuvert = false; // une sorte de courrier à la fois
            OnPropertyChanged(nameof(TypesEntete));
            OnPropertyChanged(nameof(TndPertinent));
        }
    }

    // ── Courrier personnalisé (étape 3) ───────────────────────────────────

    public ObservableCollection<DestinataireChoix> DestinatairesChoix { get; } = new();
    public ObservableCollection<SourceChoix> Sources { get; } = new();
    public ObservableCollection<string> Manques { get; } = new();

    private ContexteCourrier? _contexte;

    private bool _persoOuvert;
    public bool PersoOuvert
    {
        get => _persoOuvert;
        set
        {
            if (!SetProperty(ref _persoOuvert, value)) return;
            if (value)
            {
                TypesOuverts = false;
                if (_contexte == null) _ = ChargerContexteAsync();
            }
            OnPropertyChanged(nameof(PersoEntete));
        }
    }

    public string PersoEntete => $"{(PersoOuvert ? "▾" : "▸")}  COURRIER PERSONNALISÉ"
        + (!PersoOuvert && LibelleDestinataire.Length > 0 ? $"  ({LibelleDestinataire})" : "");

    public Destinataire? DestinataireChoisi => DestinatairesChoix.FirstOrDefault(d => d.EstChoisi)?.Destinataire;

    private string _nomDestinataire = "";
    /// <summary>« Mme Martin, directrice de l'école… » : facultatif, va dans « À l'attention de ».</summary>
    public string NomDestinataire { get => _nomDestinataire; set => SetProperty(ref _nomDestinataire, value); }

    private string _ceQueJeVeuxDire = "";
    public string CeQueJeVeuxDire
    {
        get => _ceQueJeVeuxDire;
        set { if (SetProperty(ref _ceQueJeVeuxDire, value)) CalculerManques(); }
    }

    private bool _enDictee;
    public bool EnDictee { get => _enDictee; private set => SetProperty(ref _enDictee, value); }

    private string _consigneRetouche = "";
    public string ConsigneRetouche { get => _consigneRetouche; set => SetProperty(ref _consigneRetouche, value); }

    private bool _contexteEnChargement;
    public bool ContexteEnChargement { get => _contexteEnChargement; private set => SetProperty(ref _contexteEnChargement, value); }

    public ICommand BasculerPersoCommand { get; }
    public ICommand ChoisirDestinataireCommand { get; }
    public ICommand RetoucherCommand { get; }
    public ICommand DicterCommand { get; }

    private void ChoisirDestinataire(DestinataireChoix? choix)
    {
        if (choix == null) return;
        foreach (var d in DestinatairesChoix) d.EstChoisi = d == choix;

        // Le nom suit le destinataire : celui du précédent n'a plus de sens. Pour l'école, celle
        // de la fiche est proposée, jamais celle des notes.
        NomDestinataire = choix.Destinataire.Cle == "ecole" && !string.IsNullOrWhiteSpace(_faits?.Ecole)
            ? $"L'équipe éducative — {_faits!.Ecole!.Trim()}"
            : "";

        OnPropertyChanged(nameof(DestinataireChoisi));
        OnPropertyChanged(nameof(EstAutreDestinataire));
        OnPropertyChanged(nameof(PersoEntete));
        CalculerManques();
    }

    /// <summary>« Autre… » est choisi : la saisie du destinataire apparaît.</summary>
    public bool EstAutreDestinataire => DestinataireChoisi?.Cle == Destinataires.CleAutre;

    private string _destinataireAutre = "";
    /// <summary>Un destinataire hors liste : « Avocat de la mère », « Club de football »…</summary>
    public string DestinataireAutre
    {
        get => _destinataireAutre;
        set { if (SetProperty(ref _destinataireAutre, value)) { CalculerManques(); OnPropertyChanged(nameof(PersoEntete)); } }
    }

    /// <summary>Ce que le modèle et l'en-tête reçoivent comme destinataire.</summary>
    private string LibelleDestinataire
        => EstAutreDestinataire ? DestinataireAutre.Trim() : DestinataireChoisi?.Libelle ?? "";

    // Les options du mode Console, toujours affichées, « Automatique » par défaut.
    public string[] OptionsTons => OptionsCourrier.Tons;
    public string[] OptionsLongueurs => OptionsCourrier.Longueurs;
    public string[] OptionsFormats => OptionsCourrier.Formats;
    public string[] OptionsPrudences => OptionsCourrier.Prudences;
    public string[] OptionsUrgences => OptionsCourrier.Urgences;

    private string _ton = OptionsCourrier.Auto;
    public string Ton { get => _ton; set => SetProperty(ref _ton, value); }
    private string _longueur = OptionsCourrier.Auto;
    public string Longueur { get => _longueur; set => SetProperty(ref _longueur, value); }
    private string _format = OptionsCourrier.Auto;
    public string Format { get => _format; set => SetProperty(ref _format, value); }
    private string _prudence = OptionsCourrier.Auto;
    public string Prudence { get => _prudence; set => SetProperty(ref _prudence, value); }
    private string _urgence = OptionsCourrier.Auto;
    public string Urgence { get => _urgence; set => SetProperty(ref _urgence, value); }

    private async Task ChargerContexteAsync()
    {
        if (_patient == null) return;
        var dossier = _patient.DirectoryPath;
        ContexteEnChargement = true;
        try
        {
            var contexte = await Task.Run(() => CourrierContexteService.Construire(dossier));
            if (_patient?.DirectoryPath != dossier) return; // patient changé entre-temps
            _contexte = contexte;
            Sources.Clear();
            foreach (var s in contexte.Sources.Where(s => s.Cle.Length > 0)) Sources.Add(new SourceChoix(s));
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Lecture du dossier impossible : {ex.Message}";
        }
        finally
        {
            ContexteEnChargement = false;
            CalculerManques();
        }
    }

    /// <summary>Ce qui manque, signalé AVANT la rédaction : jamais de seconde rédaction pour le combler.</summary>
    private void CalculerManques()
    {
        Manques.Clear();
        if (DestinataireChoisi == null) Manques.Add("Choisissez un destinataire.");
        else if (EstAutreDestinataire && string.IsNullOrWhiteSpace(DestinataireAutre)) Manques.Add("Précisez le destinataire.");
        if (string.IsNullOrWhiteSpace(CeQueJeVeuxDire)) Manques.Add("Dites ce que le courrier doit dire.");
        if (_faits != null && !_faits.EstUneFille && !_faits.EstUnGarcon)
            Manques.Add("Fille ou garçon : à indiquer en haut, sinon le courrier reste au masculin.");
        if (DestinataireChoisi?.ParleDeLEcole == true && _faits != null)
        {
            if (string.IsNullOrWhiteSpace(_faits.Classe) || string.IsNullOrWhiteSpace(_faits.Ecole))
                Manques.Add("Classe ou école absente de la fiche : à compléter dans la fiche administrative si le courrier en parle.");
            else if (ScolariteAConfirmer)
                Manques.Add("Scolarité non confirmée depuis la rentrée : « Vérifier » en haut.");
        }
        if (_contexte != null && _contexte.Sections.Count == 0)
            Manques.Add("Rien à lire dans le dossier : le courrier ne s'appuiera que sur ce que vous écrivez.");
    }

    private async Task BasculerDicteeAsync()
    {
        if (_voix == null) return;
        try { await _voix.ToggleRecordingAsync(); }
        catch (Exception ex) { StatusMessage = $"❌ Dictée : {ex.Message}"; }
    }

    private async Task ArreterDicteeAsync()
    {
        if (_voix?.IsRecording == true)
            try { await _voix.StopRecordingAsync(); } catch { }
    }

    private bool PeutRediger()
    {
        if (IsBusy) return false;
        if (PersoOuvert) return DestinataireChoisi != null && LibelleDestinataire.Length > 0
                                && !string.IsNullOrWhiteSpace(CeQueJeVeuxDire);
        return Types.Any(t => t.EstCoche);
    }

    private async Task RedigerPersonnaliseAsync()
    {
        if (_patient == null || DestinataireChoisi is not { } destinataire) return;
        await ArreterDicteeAsync();
        if (_contexte == null) await ChargerContexteAsync();

        ChargerFaits();
        var faits = _faits!;
        var cles = Sources.Where(s => s.EstCoche).Select(s => s.Cle).ToHashSet();
        var contexte = _contexte?.Composer(cles) ?? "";
        var libelle = LibelleDestinataire;
        var aLAttention = string.IsNullOrWhiteSpace(NomDestinataire) ? libelle : NomDestinataire.Trim();
        var options = new OptionsCourrier(Ton, Longueur, Format, Prudence, Urgence);

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        IsBusy = true;
        Courriers.Clear();
        try
        {
            var rempli = new CourrierTypeRempli(aLAttention, "…", "", Array.Empty<string>(), Personnalise: true);
            var produit = new CourrierProduit("Courrier personnalisé", rempli, null, EtapesConsultation.EtapeCourrierPersonnalise)
            {
                EnCours = true
            };
            Courriers.Add(produit);
            CourrierAffiche = produit;
            OnPropertyChanged(nameof(PlusieursCourriers));

            var tampon = new StringBuilder();
            var (ok, redige, erreur) = await _redaction.RedigerPersonnaliseAsync(
                faits, destinataire, libelle, NomDestinataire, CeQueJeVeuxDire, options, contexte,
                jeton => Ui(() => { tampon.Append(jeton); produit.Texte = tampon.ToString(); }),
                msg => Ui(() => StatusMessage = msg),
                _cts.Token,
                destinataire.Cle == Destinataires.CleAutre ? null : Memoire?.Fiche(destinataire.Cle));
            produit.EnCours = false;

            if (!ok || redige == null)
            {
                produit.Texte = "";
                produit.Alertes.Add($"La rédaction a échoué : {erreur}");
                StatusMessage = $"❌ {erreur}";
                return;
            }

            if (redige.ALAttention != null) produit.Destinataire = redige.ALAttention;
            produit.Objet = $"{redige.Objet} – {faits.Prenom} {faits.Nom.ToUpperInvariant()}"
                            + (faits.AgeTexte(DateTime.Today) is { } age ? $", {age}" : "");
            produit.Texte = redige.Corps;
            produit.BrouillonMed = redige.Corps;
            produit.DestinataireCle = destinataire.Cle;
            produit.DestinataireLibelle = libelle;
            produit.CeQueJeVeuxDire = CeQueJeVeuxDire.Trim();
            produit.Options = new Dictionary<string, string>
            {
                ["ton"] = options.Ton, ["longueur"] = options.Longueur, ["format"] = options.Format,
                ["prudence"] = options.Prudence, ["urgence"] = options.Urgence
            }.Where(kv => kv.Value != OptionsCourrier.Auto).ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var a in CourrierVerification.Verifier(produit.Texte, faits, rempli, null, DateTime.Today))
                produit.Alertes.Add(a);
            StatusMessage = produit.Alertes.Count > 0 ? "⚠️ À relire : voir les alertes sous le courrier." : "✅ Courrier prêt.";
        }
        finally
        {
            IsBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Retravaille le courrier affiché selon une consigne courte, avec le modèle qui l'a écrit.</summary>
    private async Task RetoucherAsync()
    {
        if (CourrierAffiche is not { } produit || _faits == null || string.IsNullOrWhiteSpace(ConsigneRetouche)) return;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        IsBusy = true;
        var avant = produit.Texte;
        try
        {
            produit.EnCours = true;
            var tampon = new StringBuilder();
            var (ok, texte, erreur) = await _redaction.RetoucherAsync(produit.EtapeId, avant, ConsigneRetouche,
                jeton => Ui(() => { tampon.Append(jeton); produit.Texte = tampon.ToString(); }),
                msg => Ui(() => StatusMessage = msg),
                _cts.Token);
            produit.EnCours = false;

            // Retouche ratée : on rend le texte d'avant, intact.
            produit.Texte = ok ? texte : avant;
            produit.Alertes.Clear();
            foreach (var a in CourrierVerification.Verifier(produit.Texte, _faits, produit.Rempli, produit.Medicament, DateTime.Today))
                produit.Alertes.Add(a);
            if (ok) ConsigneRetouche = "";
            StatusMessage = ok ? "✅ Retouche faite." : $"❌ Retouche impossible : {erreur}";
        }
        finally
        {
            produit.EnCours = false;
            IsBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>« ▸ COURRIERS TYPES (2 cochés) » quand la liste est repliée.</summary>
    public string TypesEntete
    {
        get
        {
            var n = Types.Count(t => t.EstCoche);
            var suffixe = !TypesOuverts && n > 0 ? $"  ({n} coché{(n > 1 ? "s" : "")})" : "";
            return $"{(TypesOuverts ? "▾" : "▸")}  COURRIERS TYPES{suffixe}";
        }
    }

    public ICommand BasculerTypesCommand { get; private set; } = null!;

    /// <summary>Ouvre ce que Med lira pour un courrier personnalisé (étape 2 du plan : à relire).</summary>
    public ICommand VoirContexteCommand { get; private set; } = null!;

    private async Task VoirContexteAsync()
    {
        if (_patient == null) return;
        var dossier = _patient.DirectoryPath;
        StatusMessage = "⏳ Lecture du dossier...";
        try
        {
            var contexte = _contexte ?? await Task.Run(() => CourrierContexteService.Construire(dossier));
            StatusMessage = "";
            new Views.Consultation.Courrier.ContexteCourrierWindow(_patient.NomComplet, contexte)
            {
                Owner = Application.Current?.MainWindow
            }.Show();
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ Lecture du dossier impossible : {ex.Message}";
        }
    }

    public bool PlusieursCourriers => Courriers.Count > 1;

    public ICommand RedigerCommand { get; }
    public ICommand EnregistrerCommand { get; }
    public ICommand ImprimerCommand { get; }
    public ICommand PdfCommand { get; }
    public ICommand PilotageCommand { get; }
    public ICommand FermerCommand { get; }
    public ICommand VerifierScolariteCommand { get; }
    public ICommand ChoisirSexeCommand { get; }

    /// <summary>
    /// La fiche ne dit pas si c'est une fille ou un garçon (près de la moitié des fiches au
    /// 26/10/2026) : sans cela, le courrier reste au masculin.
    /// </summary>
    private bool _sexeInconnu;
    public bool SexeInconnu { get => _sexeInconnu; private set => SetProperty(ref _sexeInconnu, value); }

    // ── Ouverture ─────────────────────────────────────────────────────────

    public bool Ouvrir(PatientIndexEntry patient)
    {
        _patient = patient;
        Courriers.Clear();
        CourrierAffiche = null;
        ExplorationTnd = false;
        TypesOuverts = false;
        PersoOuvert = false;
        StatusMessage = "";
        OnPropertyChanged(nameof(PlusieursCourriers));

        // Le courrier personnalisé repart de zéro : autre patient, autre dossier.
        _contexte = null;
        Sources.Clear();
        foreach (var d in DestinatairesChoix) d.EstChoisi = false;
        NomDestinataire = "";
        DestinataireAutre = "";
        CeQueJeVeuxDire = "";
        ConsigneRetouche = "";
        Ton = Longueur = Format = Prudence = Urgence = OptionsCourrier.Auto;
        OnPropertyChanged(nameof(DestinataireChoisi));
        OnPropertyChanged(nameof(EstAutreDestinataire));
        OnPropertyChanged(nameof(PersoEntete));

        if (!ChargerFaits()) return false;
        ChargerCourriersPrecedents();

        var (ok, types, erreur) = _typesService.Charger();
        foreach (var t in Types) t.PropertyChanged -= SurChoixChange;
        Types.Clear();
        if (!ok) StatusMessage = $"❌ {erreur}";

        var medicament = SafeMedicament(patient.DirectoryPath);
        var antecedents = SafeAntecedents(patient.DirectoryPath);
        foreach (var type in types)
        {
            var choix = new CourrierTypeChoix(type);
            if (type.DemandeMedicament && medicament != null) choix.Medicament = medicament;
            if (type.DemandeAntecedents && antecedents != null) choix.Antecedents = antecedents;
            choix.PropertyChanged += SurChoixChange;
            Types.Add(choix);
        }
        OnPropertyChanged(nameof(TndPertinent));
        OnPropertyChanged(nameof(TypesEntete));
        return true;
    }

    private bool ChargerFaits()
    {
        if (_patient == null) return false;
        var (ok, faits, erreur) = CourrierContexteService.LireFaits(_patient.DirectoryPath, _patient);
        if (!ok || faits == null)
        {
            MessageBox.Show(erreur ?? "Fiche du patient illisible.", "Courrier", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        _faits = faits;

        var age = faits.AgeTexte(DateTime.Today);
        Titre = $"✉ Courrier — {faits.Prenom} {faits.Nom.ToUpperInvariant()}" + (age != null ? $", {age}" : "");
        Scolarite = faits.ScolariteTexte.Length > 0 ? faits.ScolariteTexte : "Classe et école non renseignées";
        ScolariteAConfirmer = faits.ScolariteAConfirmer(DateTime.Today);
        SexeInconnu = !faits.EstUneFille && !faits.EstUnGarcon;
        CalculerManques();
        return true;
    }

    private static string? SafeMedicament(string dossier)
    {
        try { return CartePatientService.PremierMedicament(dossier); }
        catch { return null; }
    }

    /// <summary>Le bloc « ATCDs médicaux & psychiatriques » de la 1ère consultation, à relire avant envoi.</summary>
    private static string? SafeAntecedents(string dossier)
    {
        try { return CartePatientService.BlocPremiereConsultation(dossier, "atcds"); }
        catch { return null; }
    }

    private void ChoisirSexe(string? sexe)
    {
        if (_patient == null || sexe is not ("F" or "H")) return;
        var (ok, erreur) = CourrierContexteService.EnregistrerSexe(_patient.DirectoryPath, sexe);
        if (!ok) { StatusMessage = $"❌ Fiche non mise à jour : {erreur}"; return; }

        _patient.Sexe = sexe; // le reste de Med lit aussi l'entrée d'index en mémoire
        ChargerFaits();
        StatusMessage = Courriers.Any()
            ? "✅ Fiche mise à jour. Relancez « Rédiger » pour accorder le courrier."
            : "✅ Fiche mise à jour.";
    }

    private void SurChoixChange(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CourrierTypeChoix.EstCoche)) return;
        OnPropertyChanged(nameof(TndPertinent));
        OnPropertyChanged(nameof(TypesEntete));
    }

    /// <summary>
    /// La question de rentrée existante : elle confirme ou corrige l'école et la classe dans la
    /// fiche. Puis on relit la fiche, puisque c'est elle qui fait foi.
    /// </summary>
    private void VerifierScolarite()
    {
        if (_patient == null) return;
        var avant = _faits?.DateConfirmationScolarite;
        var misAJour = ScolariteRentreeService.DemanderSiNecessaire(_patient.DirectoryPath, Application.Current?.MainWindow);
        ChargerFaits();
        if (!misAJour && _faits?.DateConfirmationScolarite == avant && ScolariteAConfirmer)
            StatusMessage = "Scolarité toujours à confirmer.";
        else if (Courriers.Any())
            StatusMessage = "⚠️ Scolarité mise à jour : relancez la rédaction pour l'appliquer aux courriers.";
    }

    // ── Rédaction ─────────────────────────────────────────────────────────

    private async Task RedigerAsync()
    {
        if (_patient == null || _faits == null) return;
        if (PersoOuvert) { await RedigerPersonnaliseAsync(); return; }

        var choisis = Types.Where(t => t.EstCoche).ToList();
        var sansMedicament = choisis.FirstOrDefault(t => t.DemandeMedicament && string.IsNullOrWhiteSpace(t.Medicament));
        if (sansMedicament != null)
        {
            StatusMessage = $"⚠️ {sansMedicament.Libelle} : indiquez le médicament envisagé.";
            return;
        }

        // La fiche peut avoir changé depuis l'ouverture (fiche administrative, rentrée).
        ChargerFaits();
        var faits = _faits!;

        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsBusy = true;
        Courriers.Clear();
        try
        {
            var produits = choisis.Select(c =>
            {
                var saisie = new SaisieCourrierType(c.Motif, c.Medicament, c.Precisions, ExplorationTnd && c.Type.ConnaitTnd,
                                                    c.DemandeAntecedents ? c.Antecedents : null);
                var rempli = CourrierTypeRemplissage.Remplir(c.Type, faits, saisie, DateTime.Today);
                return (choix: c, saisie, produit: new CourrierProduit(c.Libelle, rempli,
                                                                     c.DemandeMedicament ? c.Medicament.Trim() : null));
            }).ToList();

            foreach (var p in produits) Courriers.Add(p.produit);
            CourrierAffiche = Courriers.FirstOrDefault();
            OnPropertyChanged(nameof(PlusieursCourriers));

            foreach (var (choix, saisie, produit) in produits)
            {
                if (ct.IsCancellationRequested) break;
                CourrierAffiche = produit;

                if (!CourrierRedactionService.ModeleUtile(faits, saisie))
                {
                    produit.Texte = produit.Rempli.Corps;
                    produit.BrouillonMed = produit.Texte;
                }
                else
                {
                    produit.EnCours = true;
                    var tampon = new StringBuilder();
                    var (ok, texte, erreur) = await _redaction.AccorderCourrierTypeAsync(
                        produit.Rempli, faits, saisie,
                        jeton => Ui(() => { tampon.Append(jeton); produit.Texte = tampon.ToString(); }),
                        msg => Ui(() => StatusMessage = msg),
                        ct);
                    produit.EnCours = false;

                    // Échec du modèle : le texte rempli sans accord vaut mieux qu'une page vide.
                    produit.Texte = ok ? texte : produit.Rempli.Corps;
                    produit.BrouillonMed = produit.Texte;
                    if (!ok) produit.Alertes.Add($"Le modèle n'a pas pu accorder le texte ({erreur}) : texte de base affiché, à relire.");
                }

                foreach (var a in CourrierVerification.Verifier(produit.Texte, faits, produit.Rempli, produit.Medicament, DateTime.Today))
                    produit.Alertes.Add(a);
            }

            CourrierAffiche = Courriers.FirstOrDefault();
            StatusMessage = Courriers.Any(c => c.Alertes.Count > 0)
                ? "⚠️ À relire : voir les alertes sous le courrier."
                : Courriers.Count > 1 ? $"✅ {Courriers.Count} courriers prêts." : "✅ Courrier prêt.";
        }
        finally
        {
            IsBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private static void Ui(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) action();
        else d.BeginInvoke(action);
    }

    // ── Enregistrement, impression ────────────────────────────────────────

    /// <summary>
    /// Même format et même dossier que le mode Console : .md avec en-tête YAML, puis .docx.
    /// Un courrier déjà enregistré est réécrit en place (modification après coup).
    /// </summary>
    private bool Enregistrer()
    {
        if (_patient == null || _faits == null) return false;
        var nomComplet = _patient.NomComplet;
        var tous = true;

        foreach (var c in Courriers)
        {
            // Les corrections du médecin sont revérifiées : elles peuvent, elles aussi, déplacer un fait.
            c.Alertes.Clear();
            foreach (var a in CourrierVerification.Verifier(c.Texte, _faits, c.Rempli, c.Medicament, DateTime.Today))
                c.Alertes.Add(a);

            if (c.EstEnregistre && c.CheminDocx != null && File.Exists(c.CheminDocx)) continue;

            if (c.CheminMd != null && File.Exists(c.CheminMd))
            {
                // L'en-tête YAML d'origine est gardé : la date du courrier ne change pas quand on le corrige.
                try { File.WriteAllText(c.CheminMd, (EnteteExistant(c.CheminMd) ?? EnteteYaml(nomComplet)) + c.Markdown, new UTF8Encoding(false)); }
                catch (Exception ex) { StatusMessage = $"❌ {c.Libelle} : {ex.Message}"; tous = false; continue; }
            }
            else
            {
                var (ok, message, chemin) = _letterService.SaveDraft(nomComplet, c.Markdown);
                if (!ok) { StatusMessage = $"❌ {c.Libelle} : {message}"; tous = false; continue; }
                c.CheminMd = chemin;
            }

            var (okDocx, msgDocx, docx) = _letterService.ExportToDocx(nomComplet, c.Markdown, c.CheminMd!);
            if (!okDocx) { StatusMessage = $"❌ {c.Libelle} (Word) : {msgDocx}"; tous = false; continue; }
            c.CheminDocx = docx;
            c.EstEnregistre = true;

            // Ce que le courrier apprendra à Med : le brouillon de Med à côté de la version
            // enregistrée, le destinataire et les options. Échec silencieux : le courrier, lui,
            // est enregistré.
            // Un ancien courrier rouvert sans données d'apprentissage (mode Console, avant le
            // 26/10/2026) n'en reçoit pas : il n'a ni brouillon de Med ni destinataire connu.
            if (c.SansApprentissage) continue;
            ApprentissageCourriers.Ecrire(c.CheminMd!, new DonneesApprentissage
            {
                Sorte = c.EstPersonnalise ? "personnalise" : "type",
                DestinataireCle = c.EstPersonnalise ? c.DestinataireCle : c.Libelle,
                Destinataire = c.EstPersonnalise ? c.DestinataireLibelle : c.Destinataire,
                ALAttention = c.Destinataire,
                Objet = c.Objet,
                CeQueJeVeuxDire = c.CeQueJeVeuxDire,
                Options = c.Options,
                BrouillonMed = c.BrouillonMed,
                Modele = c.EtapeId
            });

            // Les étoiles : seulement pour un courrier personnalisé, le seul qui apprend.
            if (c.EstPersonnalise && c.Notation == null)
            {
                c.Notation = new NotationEtoiles(_notes, c.CheminMd!, nomComplet, c.CeQueJeVeuxDire) { Titre = c.Objet };
                c.Notation.Notee += (_, _) => CourrierNote?.Invoke(this, EventArgs.Empty);
            }
        }

        if (tous)
        {
            StatusMessage = Courriers.Count > 1 ? $"✅ {Courriers.Count} courriers enregistrés." : "✅ Courrier enregistré.";
            ChargerCourriersPrecedents();
            CourrierEnregistre?.Invoke(this, EventArgs.Empty);
        }
        return tous;
    }

    /// <summary>L'en-tête YAML d'un courrier existant (avec sa ligne vide), ou null s'il n'en a pas.</summary>
    private static string? EnteteExistant(string cheminMd)
    {
        try
        {
            var t = File.ReadAllText(cheminMd, Encoding.UTF8).Replace("\r", "").TrimStart('﻿');
            var m = System.Text.RegularExpressions.Regex.Match(t, @"^---\n.*?\n---\n", System.Text.RegularExpressions.RegexOptions.Singleline);
            return m.Success ? m.Value + "\n" : null;
        }
        catch { return null; }
    }

    // ── Rouvrir un courrier déjà enregistré ──────────────────────────────

    /// <summary>Les courriers du patient, pour « Courriers précédents ».</summary>
    public ObservableCollection<CourrierDossierItem> CourriersPrecedents { get; } = new();

    private CourrierDossierItem? _courrierPrecedentChoisi;
    public CourrierDossierItem? CourrierPrecedentChoisi
    {
        get => _courrierPrecedentChoisi;
        set
        {
            if (!SetProperty(ref _courrierPrecedentChoisi, value) || value == null) return;
            OuvrirExistant(value);
            Ui(() => { _courrierPrecedentChoisi = null; OnPropertyChanged(nameof(CourrierPrecedentChoisi)); });
        }
    }

    private void ChargerCourriersPrecedents()
    {
        CourriersPrecedents.Clear();
        if (_patient == null) return;
        foreach (var c in CourriersDossierService.Lister(_patient.DirectoryPath, _patient.Prenom)) CourriersPrecedents.Add(c);
    }

    /// <summary>
    /// Rouvre un courrier enregistré pour le corriger, le retoucher, le réimprimer ou le noter.
    /// L'en-tête (« À l'attention de », « Objet ») et le corps sont relus du .md ; un courrier
    /// personnalisé retrouve son destinataire, son brouillon de Med et sa note.
    /// </summary>
    public void OuvrirExistant(CourrierDossierItem item)
    {
        if (_patient == null || !File.Exists(item.CheminMd)) return;
        if (Courriers.Any(c => !c.EstEnregistre && !string.IsNullOrWhiteSpace(c.Texte))
            && MessageBox.Show("Le courrier affiché n'est pas enregistré. L'abandonner ?", "Courrier",
                               MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        string texte;
        try { texte = File.ReadAllText(item.CheminMd, Encoding.UTF8).Replace("\r", "").TrimStart('﻿'); }
        catch (Exception ex) { StatusMessage = $"❌ {ex.Message}"; return; }
        texte = System.Text.RegularExpressions.Regex.Replace(texte, @"^---\n.*?\n---\n", "", System.Text.RegularExpressions.RegexOptions.Singleline);

        string destinataire = "", objet = "";
        var corps = new List<string>();
        foreach (var ligne in texte.Split('\n'))
        {
            var l = ligne.Trim();
            var a = System.Text.RegularExpressions.Regex.Match(l, @"^À l'attention de\s*:\s*(.+)$");
            var o = System.Text.RegularExpressions.Regex.Match(l, @"^#*\s*\**\s*Objet\s*:\s*(.+?)\**$");
            if (a.Success && destinataire.Length == 0) { destinataire = a.Groups[1].Value.Trim(); continue; }
            if (o.Success && objet.Length == 0) { objet = o.Groups[1].Value.Trim(); continue; }
            corps.Add(ligne);
        }

        var donnees = ApprentissageCourriers.Lire(item.CheminMd);
        var perso = donnees?.EstPersonnalise == true;
        var rempli = new CourrierTypeRempli(destinataire, objet, "", Array.Empty<string>(), Personnalise: perso);
        var produit = new CourrierProduit($"{item.DateTexte} — {item.Type}", rempli, null,
                                          perso ? EtapesConsultation.EtapeCourrierPersonnalise : EtapesConsultation.EtapeCourrierType)
        {
            Texte = string.Join("\n", corps).Trim(),
            CheminMd = item.CheminMd,
            CheminDocx = File.Exists(item.CheminDocx) ? item.CheminDocx : null,
            BrouillonMed = donnees?.BrouillonMed ?? "",
            DestinataireCle = donnees?.DestinataireCle ?? "",
            DestinataireLibelle = donnees?.Destinataire ?? "",
            CeQueJeVeuxDire = donnees?.CeQueJeVeuxDire ?? "",
            Options = donnees?.Options ?? new Dictionary<string, string>(),
            SansApprentissage = donnees == null
        };
        produit.EstEnregistre = produit.CheminDocx != null; // après Texte : le modifier remet ce drapeau à faux
        if (perso)
        {
            produit.Notation = new NotationEtoiles(_notes, item.CheminMd, _patient.NomComplet, produit.CeQueJeVeuxDire) { Titre = objet };
            produit.Notation.Notee += (_, _) => CourrierNote?.Invoke(this, EventArgs.Empty);
        }

        Courriers.Clear();
        Courriers.Add(produit);
        CourrierAffiche = produit;
        OnPropertyChanged(nameof(PlusieursCourriers));
        StatusMessage = $"Courrier du {item.DateTexte} rouvert : modifiez, retouchez, puis « Enregistrer » (il garde sa date).";
    }

    private static string EnteteYaml(string nomComplet)
        => $"---\npatient: \"{nomComplet}\"\ndate: \"{DateTime.Now:yyyy-MM-ddTHH:mm}\"\ntype: \"courrier\"\nstatus: \"brouillon\"\n---\n\n";

    private static void MarquerStatutEnvoye(string? cheminMd)
    {
        if (string.IsNullOrWhiteSpace(cheminMd) || !File.Exists(cheminMd)) return;
        try
        {
            var texte = File.ReadAllText(cheminMd, Encoding.UTF8);
            var maj = System.Text.RegularExpressions.Regex.Replace(
                texte,
                @"^status:\s*""?brouillon""?",
                "status: \"envoye\"",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            if (!string.Equals(texte, maj, StringComparison.Ordinal))
                File.WriteAllText(cheminMd, maj, Encoding.UTF8);
        }
        catch { }
    }

    private void Imprimer()
    {
        if (!Enregistrer()) return;
        foreach (var c in Courriers.Where(c => c.CheminDocx != null))
        {
            try
            {
                Process.Start(new ProcessStartInfo(c.CheminDocx!) { UseShellExecute = true, Verb = "print" });
                MarquerStatutEnvoye(c.CheminMd);
            }
            catch (Exception ex) { StatusMessage = $"❌ Impression de « {c.Libelle} » impossible : {ex.Message}"; return; }
        }
        StatusMessage = "🖨 Envoyé à l'imprimante.";
    }

    private void OuvrirPdf()
    {
        if (!Enregistrer()) return;
        foreach (var c in Courriers.Where(c => c.CheminDocx != null))
        {
            var pdf = Path.ChangeExtension(c.CheminDocx!, ".pdf");
            if (!_docxToPdf.ConvertDocxToPdf(c.CheminDocx!, pdf))
            {
                StatusMessage = $"❌ Conversion PDF de « {c.Libelle} » impossible.";
                return;
            }
            MarquerStatutEnvoye(c.CheminMd);
            try { Process.Start(new ProcessStartInfo(pdf) { UseShellExecute = true }); }
            catch (Exception ex) { StatusMessage = $"❌ {ex.Message}"; return; }
        }
    }

    private void EnvoyerPilotage()
    {
        if (!Enregistrer()) return;
        foreach (var c in Courriers.Where(c => c.CheminDocx != null))
            EnvoiPilotageDemande?.Invoke(this, c.CheminDocx!);
    }

    private void Fermer()
    {
        if (Courriers.Any(c => !c.EstEnregistre && !string.IsNullOrWhiteSpace(c.Texte)))
        {
            var r = MessageBox.Show("Un courrier n'est pas enregistré. Fermer quand même ?", "Courrier",
                                    MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }
        _cts?.Cancel();
        _ = ArreterDicteeAsync();
        FermetureDemandee?.Invoke(this, EventArgs.Empty);
    }
}
