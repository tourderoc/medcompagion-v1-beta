using System;
using MedCompanion.Helpers;
using MedCompanion.Services;
using MedCompanion.Services.Courriers;

namespace MedCompanion.ViewModels;

/// <summary>
/// Une cartouche de l'intercalaire Courriers (onglet DOCS) ou de la liste « à noter » :
/// le courrier, ses étoiles, et « à noter » tant qu'un courrier personnalisé n'est pas noté.
/// </summary>
public class CourrierCartouche : ObservableObject
{
    public CourrierDossierItem Item { get; }
    public NotationEtoiles Notation { get; }

    /// <summary>Le courrier a été rédigé en consultation comme courrier personnalisé : il peut apprendre.</summary>
    public bool EstPersonnalise { get; }

    public event EventHandler? Notee;

    public CourrierCartouche(CourrierDossierItem item, LetterRatingService? notes, string? patient)
    {
        Item = item;
        var donnees = ApprentissageCourriers.Lire(item.CheminMd);
        EstPersonnalise = donnees?.EstPersonnalise == true;
        Notation = new NotationEtoiles(notes, item.CheminMd, patient, donnees?.CeQueJeVeuxDire)
        {
            Titre = $"{item.Type} — {item.DateTexte}"
        };
        Notation.Notee += (_, _) =>
        {
            OnPropertyChanged(nameof(ANoter));
            Notee?.Invoke(this, EventArgs.Empty);
        };
    }

    public string Type => Item.Type;
    public string Destinataire => Item.Destinataire;
    public string DateTexte => Item.DateTexte;
    public string Resume => Item.Resume;

    /// <summary>Le badge « à noter » : personnalisé et pas encore noté.</summary>
    public bool ANoter => EstPersonnalise && !Notation.EstNote;
}
