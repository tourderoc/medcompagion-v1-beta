using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using MedCompanion.Commands;
using MedCompanion.Helpers;
using MedCompanion.Models;
using MedCompanion.Services;

namespace MedCompanion.ViewModels;

/// <summary>Une étoile cliquable.</summary>
public record EtoileVue(int Numero, bool Pleine, ICommand Commande);

/// <summary>
/// La note d'un courrier, de 1 à 5 étoiles, et son commentaire quand elle est mauvaise
/// (PLAN_COURRIERS_CONSULTATION.md, étape 4). Même fichier que le mode Console
/// (letter-ratings.json, clé : le chemin du .md) : une note donnée dans un mode se voit dans l'autre.
/// Sert dans la fenêtre Courrier, sur les cartouches DOCS et dans la liste « à noter ».
/// </summary>
public class NotationEtoiles : ObservableObject
{
    private readonly LetterRatingService? _service;
    private readonly string _cheminMd;
    private readonly string? _patient;
    private readonly string? _demande;

    /// <summary>Une note vient d'être donnée ou changée.</summary>
    public event EventHandler? Notee;

    public NotationEtoiles(LetterRatingService? service, string cheminMd, string? patient = null, string? demande = null)
    {
        _service = service;
        _cheminMd = cheminMd;
        _patient = patient;
        _demande = demande;
        NoterCommand = new RelayCommand(p => { if (p is int n) Noter(n); });

        if (service?.GetRatingForLetter(cheminMd) is { } existante)
        {
            _note = existante.Rating;
            _commentaire = existante.Comment ?? "";
        }
    }

    public ICommand NoterCommand { get; }

    private int _note;
    /// <summary>0 : pas encore noté.</summary>
    public int Note
    {
        get => _note;
        private set
        {
            if (!SetProperty(ref _note, value)) return;
            OnPropertyChanged(nameof(Etoiles));
            OnPropertyChanged(nameof(EstNote));
            OnPropertyChanged(nameof(DemandeCommentaire));
        }
    }

    public bool EstNote => Note > 0;

    /// <summary>
    /// À 3 étoiles ou moins : « Qu'est-ce qui n'allait pas ? », en fenêtre au moment de noter
    /// (demande du médecin, 26/10/2026). C'est ce qui apprend le plus.
    /// </summary>
    public const int SeuilRemarque = 3;
    public bool DemandeCommentaire => Note is >= 1 and <= SeuilRemarque;

    /// <summary>Le titre du courrier, affiché dans la fenêtre de remarque.</summary>
    public string Titre { get; set; } = "";

    private string _commentaire = "";
    public string Commentaire
    {
        get => _commentaire;
        set { if (SetProperty(ref _commentaire, value) && Note > 0) Enregistrer(); }
    }

    public IReadOnlyList<EtoileVue> Etoiles
        => Enumerable.Range(1, 5).Select(i => new EtoileVue(i, i <= Note, NoterCommand)).ToList();

    public void Noter(int n)
    {
        if (n is < 1 or > 5) return;
        Note = n;
        Enregistrer();

        if (n <= SeuilRemarque)
        {
            var fenetre = new Views.Consultation.Courrier.RemarqueCourrierWindow(n, Titre, Commentaire)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };
            if (fenetre.ShowDialog() == true && fenetre.Remarque != null)
                Commentaire = fenetre.Remarque; // enregistre aussi la note
        }
        Notee?.Invoke(this, EventArgs.Empty);
    }

    private void Enregistrer()
    {
        if (_service == null) return;
        var existante = _service.GetRatingForLetter(_cheminMd);
        _service.AddOrUpdateRating(new LetterRating
        {
            Id = existante?.Id ?? Guid.NewGuid().ToString(),
            LetterPath = _cheminMd,
            Rating = Note,
            Comment = string.IsNullOrWhiteSpace(Commentaire) ? null : Commentaire.Trim(),
            RatingDate = DateTime.Now,
            MCCId = existante?.MCCId,
            MCCName = existante?.MCCName,
            UserRequest = _demande ?? existante?.UserRequest,
            PatientName = _patient ?? existante?.PatientName
        });
    }
}
